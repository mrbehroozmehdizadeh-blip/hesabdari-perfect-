-- Full, audited reversal of cheque allocations before a cheque can be bounced or cancelled.
BEGIN;

ALTER TABLE treasury_instrument_invoice_allocations
 ADD CONSTRAINT uq_tiia_tenant_company_id UNIQUE(tenant_id,company_id,id);

CREATE TABLE treasury_instrument_invoice_allocation_reversals (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL,
 company_id uuid NOT NULL,
 allocation_id uuid NOT NULL,
 amount numeric(28,8) NOT NULL,
 reason varchar(500) NOT NULL,
 created_by uuid NOT NULL,
 created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_tiia_reversal_company FOREIGN KEY(tenant_id,company_id)
  REFERENCES companies(tenant_id,id),
 CONSTRAINT fk_tiia_reversal_allocation FOREIGN KEY(tenant_id,company_id,allocation_id)
  REFERENCES treasury_instrument_invoice_allocations(tenant_id,company_id,id),
 CONSTRAINT uq_tiia_reversal_allocation UNIQUE(tenant_id,company_id,allocation_id),
 CONSTRAINT ck_tiia_reversal_amount CHECK(amount>0),
 CONSTRAINT ck_tiia_reversal_reason CHECK(length(btrim(reason)) BETWEEN 1 AND 500)
);
CREATE INDEX ix_tiia_reversal_allocation
 ON treasury_instrument_invoice_allocation_reversals(tenant_id,company_id,allocation_id);

ALTER TABLE treasury_instrument_invoice_allocation_reversals ENABLE ROW LEVEL SECURITY;
ALTER TABLE treasury_instrument_invoice_allocation_reversals FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_tiia_reversals
 ON treasury_instrument_invoice_allocation_reversals
 USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid)
 WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
GRANT SELECT,INSERT ON TABLE treasury_instrument_invoice_allocation_reversals TO samaneh_runtime;

CREATE OR REPLACE FUNCTION guard_treasury_invoice_allocation_reversal()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE allocation_amount numeric(28,8); current_status varchar(12);
BEGIN
 IF TG_OP<>'INSERT' THEN
  RAISE EXCEPTION 'Treasury invoice allocation reversals are append-only';
 END IF;

 SELECT a.amount,i.instrument_status
   INTO allocation_amount,current_status
   FROM treasury_instrument_invoice_allocations a
   JOIN treasury_instruments i
     ON i.tenant_id=a.tenant_id AND i.company_id=a.company_id AND i.id=a.instrument_id
  WHERE a.tenant_id=NEW.tenant_id AND a.company_id=NEW.company_id AND a.id=NEW.allocation_id
  FOR UPDATE OF a,i;

 IF NOT FOUND THEN RAISE EXCEPTION 'Allocation not found in tenant/company scope'; END IF;
 IF NEW.amount<>allocation_amount THEN
  RAISE EXCEPTION 'Allocation reversal must match the complete allocation amount';
 END IF;
 IF current_status NOT IN ('RECEIVED','DEPOSITED','ISSUED') THEN
  RAISE EXCEPTION 'Only an active instrument allocation can be reversed';
 END IF;
 IF length(btrim(NEW.reason))=0 THEN
  RAISE EXCEPTION 'A reason is required to reverse an instrument allocation';
 END IF;
 RETURN NEW;
END $$;

CREATE TRIGGER trg_guard_tiia_reversal
 BEFORE INSERT OR UPDATE OR DELETE ON treasury_instrument_invoice_allocation_reversals
 FOR EACH ROW EXECUTE FUNCTION guard_treasury_invoice_allocation_reversal();

CREATE OR REPLACE FUNCTION guard_treasury_instrument_status()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF (NEW.tenant_id,NEW.company_id,NEW.partner_id,NEW.instrument_type,NEW.instrument_number,
     NEW.bank_name,NEW.account_number_masked,NEW.issue_date,NEW.due_date,NEW.amount,
     NEW.currency_code,NEW.description,NEW.created_by)
    IS DISTINCT FROM
    (OLD.tenant_id,OLD.company_id,OLD.partner_id,OLD.instrument_type,OLD.instrument_number,
     OLD.bank_name,OLD.account_number_masked,OLD.issue_date,OLD.due_date,OLD.amount,
     OLD.currency_code,OLD.description,OLD.created_by) THEN
   RAISE EXCEPTION 'Treasury instrument source details are immutable; create a correcting instrument';
 END IF;

 IF NEW.instrument_status=OLD.instrument_status THEN RETURN NEW; END IF;

 IF NEW.instrument_status IN ('BOUNCED','CANCELLED') AND EXISTS (
    SELECT 1
      FROM treasury_instrument_invoice_allocations a
      LEFT JOIN treasury_instrument_invoice_allocation_reversals r
        ON r.tenant_id=a.tenant_id AND r.company_id=a.company_id AND r.allocation_id=a.id
     WHERE a.tenant_id=OLD.tenant_id AND a.company_id=OLD.company_id
       AND a.instrument_id=OLD.id AND r.id IS NULL
 ) THEN
   RAISE EXCEPTION 'Reverse every invoice allocation with a reason before bouncing or cancelling this instrument';
 END IF;

 IF NOT (
   (OLD.instrument_status='RECEIVED' AND NEW.instrument_status IN ('DEPOSITED','CLEARED','BOUNCED','CANCELLED')) OR
   (OLD.instrument_status='DEPOSITED' AND NEW.instrument_status IN ('CLEARED','BOUNCED')) OR
   (OLD.instrument_status='ISSUED' AND NEW.instrument_status IN ('PAID','BOUNCED','CANCELLED'))
 ) THEN
   RAISE EXCEPTION 'Invalid treasury instrument status transition: % -> %',OLD.instrument_status,NEW.instrument_status;
 END IF;
 NEW.updated_at=now();
 RETURN NEW;
END $$;

COMMIT;

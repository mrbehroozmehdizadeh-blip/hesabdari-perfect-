-- Link cheque instruments to invoice settlements without double-counting exposure.
-- uq_invoice_settlement_tenant_company_id is created by migration 0029; add only
-- the invoice-scoped unique key needed by the composite settlement foreign key.
BEGIN;

ALTER TABLE invoice_settlements
 ADD CONSTRAINT uq_invoice_settlement_invoice_link UNIQUE(tenant_id,company_id,invoice_id,id);

CREATE TABLE treasury_instrument_invoice_allocations(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL,
 company_id uuid NOT NULL,
 instrument_id uuid NOT NULL,
 invoice_id uuid NOT NULL,
 settlement_id uuid NOT NULL,
 amount numeric(28,8) NOT NULL,
 created_by uuid NOT NULL,
 created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_tiia_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT fk_tiia_instrument FOREIGN KEY(tenant_id,company_id,instrument_id)
  REFERENCES treasury_instruments(tenant_id,company_id,id),
 CONSTRAINT fk_tiia_invoice FOREIGN KEY(tenant_id,company_id,invoice_id)
  REFERENCES invoice_documents(tenant_id,company_id,id),
 CONSTRAINT fk_tiia_settlement FOREIGN KEY(tenant_id,company_id,invoice_id,settlement_id)
  REFERENCES invoice_settlements(tenant_id,company_id,invoice_id,id),
 CONSTRAINT uq_tiia_settlement UNIQUE(tenant_id,company_id,settlement_id),
 CONSTRAINT ck_tiia_amount CHECK(amount>0)
);
CREATE INDEX ix_tiia_instrument ON treasury_instrument_invoice_allocations(tenant_id,company_id,instrument_id);
CREATE INDEX ix_tiia_invoice ON treasury_instrument_invoice_allocations(tenant_id,company_id,invoice_id);

ALTER TABLE treasury_instrument_invoice_allocations ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_tiia ON treasury_instrument_invoice_allocations
 USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid)
 WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);

CREATE OR REPLACE FUNCTION guard_treasury_invoice_allocation()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE inst treasury_instruments%ROWTYPE; inv invoice_documents%ROWTYPE;
        settlement_amount numeric(28,8); allocated numeric(28,8);
BEGIN
 IF TG_OP<>'INSERT' THEN RAISE EXCEPTION 'Treasury invoice allocations are append-only'; END IF;
 SELECT * INTO inst FROM treasury_instruments
  WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id AND id=NEW.instrument_id FOR UPDATE;
 IF NOT FOUND THEN RAISE EXCEPTION 'Treasury instrument not found in tenant/company scope'; END IF;
 SELECT * INTO inv FROM invoice_documents
  WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id AND id=NEW.invoice_id FOR UPDATE;
 IF NOT FOUND THEN RAISE EXCEPTION 'Invoice not found in tenant/company scope'; END IF;
 SELECT amount INTO settlement_amount FROM invoice_settlements
  WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id
    AND invoice_id=NEW.invoice_id AND id=NEW.settlement_id FOR UPDATE;
 IF settlement_amount IS NULL OR settlement_amount<>NEW.amount THEN
  RAISE EXCEPTION 'Allocation amount must exactly match its invoice settlement';
 END IF;
 IF inst.partner_id<>inv.partner_id OR inst.currency_code<>inv.currency_code OR
    (inv.invoice_type='SALE' AND inst.instrument_type<>'RECEIVED') OR
    (inv.invoice_type='PURCHASE' AND inst.instrument_type<>'PAYABLE') THEN
  RAISE EXCEPTION 'Instrument and invoice partner, currency or direction mismatch';
 END IF;
 IF NOT ((inst.instrument_type='RECEIVED' AND inst.instrument_status IN('RECEIVED','DEPOSITED')) OR
         (inst.instrument_type='PAYABLE' AND inst.instrument_status='ISSUED')) THEN
  RAISE EXCEPTION 'Instrument status does not permit allocation';
 END IF;
 SELECT coalesce(sum(amount),0) INTO allocated FROM treasury_instrument_invoice_allocations
  WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id AND instrument_id=NEW.instrument_id;
 IF allocated+NEW.amount>inst.amount THEN RAISE EXCEPTION 'Allocations exceed instrument face value'; END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_guard_treasury_invoice_allocation
 BEFORE INSERT OR UPDATE OR DELETE ON treasury_instrument_invoice_allocations
 FOR EACH ROW EXECUTE FUNCTION guard_treasury_invoice_allocation();

COMMIT;

-- Keep invoice balances, settlement capacity and source journals consistent after cheque reversals.
BEGIN;

CREATE OR REPLACE FUNCTION guard_invoice_settlement()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE invoice_total numeric(28,8); paid_total numeric(28,8);
BEGIN
 IF TG_OP<>'INSERT' THEN
  RAISE EXCEPTION 'Invoice settlements are append-only';
 END IF;

 SELECT grand_total INTO invoice_total FROM invoice_documents
  WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id AND id=NEW.invoice_id FOR UPDATE;
 IF invoice_total IS NULL THEN RAISE EXCEPTION 'Invoice not found in tenant/company scope'; END IF;

 SELECT coalesce(sum(s.amount),0) INTO paid_total
   FROM invoice_settlements s
  WHERE s.tenant_id=NEW.tenant_id AND s.company_id=NEW.company_id AND s.invoice_id=NEW.invoice_id
    AND NOT EXISTS (
      SELECT 1
        FROM treasury_instrument_invoice_allocations a
        JOIN treasury_instrument_invoice_allocation_reversals r
          ON r.tenant_id=a.tenant_id AND r.company_id=a.company_id AND r.allocation_id=a.id
       WHERE a.tenant_id=s.tenant_id AND a.company_id=s.company_id AND a.settlement_id=s.id
    );
 IF paid_total+NEW.amount>invoice_total THEN
  RAISE EXCEPTION 'Settlement exceeds outstanding invoice balance';
 END IF;
 RETURN NEW;
END $$;

CREATE OR REPLACE FUNCTION guard_treasury_invoice_allocation_reversal()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE allocation_amount numeric(28,8); current_status varchar(12); settlement_id uuid;
BEGIN
 IF TG_OP<>'INSERT' THEN
  RAISE EXCEPTION 'Treasury invoice allocation reversals are append-only';
 END IF;

 SELECT a.amount,i.instrument_status,a.settlement_id
   INTO allocation_amount,current_status,settlement_id
   FROM treasury_instrument_invoice_allocations a
   JOIN treasury_instruments i
     ON i.tenant_id=a.tenant_id AND i.company_id=a.company_id AND i.id=a.instrument_id
   JOIN invoice_settlements s
     ON s.tenant_id=a.tenant_id AND s.company_id=a.company_id AND s.id=a.settlement_id
  WHERE a.tenant_id=NEW.tenant_id AND a.company_id=NEW.company_id AND a.id=NEW.allocation_id
  FOR UPDATE OF a,i,s;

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
 IF EXISTS (
   SELECT 1 FROM journal_entries j
    WHERE j.tenant_id=NEW.tenant_id AND j.company_id=NEW.company_id
      AND j.source_invoice_settlement_id=settlement_id AND j.entry_status='POSTED'
 ) THEN
  RAISE EXCEPTION 'Reverse the posted settlement journal before reversing its cheque allocation';
 END IF;
 RETURN NEW;
END $$;

CREATE OR REPLACE FUNCTION guard_reversed_invoice_settlement_journal()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF NEW.entry_status='POSTED' AND NEW.source_invoice_settlement_id IS NOT NULL AND EXISTS (
   SELECT 1
     FROM treasury_instrument_invoice_allocations a
     JOIN treasury_instrument_invoice_allocation_reversals r
       ON r.tenant_id=a.tenant_id AND r.company_id=a.company_id AND r.allocation_id=a.id
    WHERE a.tenant_id=NEW.tenant_id AND a.company_id=NEW.company_id
      AND a.settlement_id=NEW.source_invoice_settlement_id
 ) THEN
  RAISE EXCEPTION 'A journal for a reversed invoice settlement cannot be posted';
 END IF;
 RETURN NEW;
END $$;

CREATE TRIGGER trg_guard_reversed_invoice_settlement_journal
 BEFORE INSERT OR UPDATE ON journal_entries
 FOR EACH ROW EXECUTE FUNCTION guard_reversed_invoice_settlement_journal();

COMMIT;

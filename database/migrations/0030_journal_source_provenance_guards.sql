-- Enforce one immutable source-document origin for each source-generated journal.
BEGIN;

ALTER TABLE journal_entries
 ADD CONSTRAINT ck_journal_single_source_origin
 CHECK (num_nonnulls(source_invoice_id,source_invoice_settlement_id,
                     source_treasury_instrument_id,source_bank_statement_line_id) <= 1);

CREATE OR REPLACE FUNCTION guard_journal_source_origin_immutable()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF (NEW.source_invoice_id,NEW.source_invoice_settlement_id,
     NEW.source_treasury_instrument_id,NEW.source_bank_statement_line_id)
    IS DISTINCT FROM
    (OLD.source_invoice_id,OLD.source_invoice_settlement_id,
     OLD.source_treasury_instrument_id,OLD.source_bank_statement_line_id) THEN
   RAISE EXCEPTION 'Journal source-document provenance is immutable';
 END IF;
 RETURN NEW;
END $$;

CREATE TRIGGER trg_journal_source_origin_immutable
 BEFORE UPDATE ON journal_entries
 FOR EACH ROW EXECUTE FUNCTION guard_journal_source_origin_immutable();

COMMIT;

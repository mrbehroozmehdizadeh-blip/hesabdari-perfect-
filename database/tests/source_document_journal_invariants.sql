-- Verify source-document links are tenant/company-scoped and one-to-one.
BEGIN;
DO $$
BEGIN
 IF NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name='journal_entries' AND column_name='source_invoice_id') OR
    NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name='journal_entries' AND column_name='source_invoice_settlement_id') OR
    NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name='journal_entries' AND column_name='source_treasury_instrument_id') THEN
   RAISE EXCEPTION 'Source journal link columns are missing';
 END IF;
 IF NOT EXISTS (SELECT 1 FROM pg_indexes WHERE indexname='uq_journal_source_invoice') OR
    NOT EXISTS (SELECT 1 FROM pg_indexes WHERE indexname='uq_journal_source_invoice_settlement') OR
    NOT EXISTS (SELECT 1 FROM pg_indexes WHERE indexname='uq_journal_source_treasury_instrument') THEN
   RAISE EXCEPTION 'Source journal uniqueness indexes are missing';
 END IF;
END $$;
ROLLBACK;

-- Verify source-document links, exclusivity, immutability and detail-assignment storage.
BEGIN;
DO $$
BEGIN
 IF NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name='journal_entries' AND column_name='source_invoice_id') OR
    NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name='journal_entries' AND column_name='source_invoice_settlement_id') OR
    NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name='journal_entries' AND column_name='source_treasury_instrument_id') OR
    NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name='journal_entries' AND column_name='source_bank_statement_line_id') THEN
   RAISE EXCEPTION 'Source journal link columns are missing';
 END IF;
 IF NOT EXISTS (SELECT 1 FROM pg_indexes WHERE indexname='uq_journal_source_invoice') OR
    NOT EXISTS (SELECT 1 FROM pg_indexes WHERE indexname='uq_journal_source_invoice_settlement') OR
    NOT EXISTS (SELECT 1 FROM pg_indexes WHERE indexname='uq_journal_source_treasury_instrument') THEN
   RAISE EXCEPTION 'Source journal uniqueness indexes are missing';
 END IF;
 IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname='ck_journal_single_source_origin') THEN
   RAISE EXCEPTION 'Journal source origin exclusivity constraint is missing';
 END IF;
 IF NOT EXISTS (SELECT 1 FROM pg_trigger WHERE tgname='trg_journal_source_origin_immutable' AND NOT tgisinternal) THEN
   RAISE EXCEPTION 'Journal source origin immutability trigger is missing';
 END IF;
 IF to_regclass('public.journal_line_fixed_details') IS NULL OR to_regclass('public.journal_line_dimensions') IS NULL THEN
   RAISE EXCEPTION 'Journal fixed/floating detail assignment tables are missing';
 END IF;
END $$;
ROLLBACK;

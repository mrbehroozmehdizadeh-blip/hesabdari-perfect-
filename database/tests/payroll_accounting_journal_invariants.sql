BEGIN;
DO $$
BEGIN
 IF to_regclass('public.payroll_account_mappings') IS NULL
    OR NOT EXISTS(SELECT 1 FROM information_schema.columns WHERE table_schema='public' AND table_name='journal_entries' AND column_name='source_payroll_run_id')
 THEN RAISE EXCEPTION 'Payroll accounting mapping or journal source link is missing'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_class WHERE oid='public.payroll_account_mappings'::regclass AND relrowsecurity)
 THEN RAISE EXCEPTION 'Payroll account mappings must enforce row-level security'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_indexes WHERE schemaname='public' AND indexname='uq_journal_source_payroll_run')
 THEN RAISE EXCEPTION 'A payroll run may generate only one source-linked journal'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='ck_journal_single_source_origin')
 THEN RAISE EXCEPTION 'Journal single-source-origin invariant is missing'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_journal_source_origin_immutable' AND NOT tgisinternal)
 THEN RAISE EXCEPTION 'Journal source-origin immutability trigger is missing'; END IF;
END $$;
ROLLBACK;

BEGIN;
DO $$
BEGIN
 IF NOT EXISTS(SELECT 1 FROM information_schema.columns WHERE table_name='payroll_runs' AND column_name='approved_by')
    OR NOT EXISTS(SELECT 1 FROM information_schema.columns WHERE table_name='payroll_runs' AND column_name='approved_at')
 THEN RAISE EXCEPTION 'Payroll approval metadata is missing'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_payroll_runs_immutable' AND NOT tgisinternal)
 THEN RAISE EXCEPTION 'Payroll run transition guard is missing'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_payroll_results_immutable' AND NOT tgisinternal)
    OR NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_payroll_lines_immutable' AND NOT tgisinternal)
 THEN RAISE EXCEPTION 'Payroll result and line immutability guards must remain enabled'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='ck_payroll_run_approval_state')
 THEN RAISE EXCEPTION 'Payroll approval state invariant is missing'; END IF;
END $$;
ROLLBACK;
BEGIN;
DO $$
BEGIN
 IF to_regclass('public.payroll_runs') IS NULL OR to_regclass('public.payroll_run_employee_results') IS NULL OR to_regclass('public.payroll_run_lines') IS NULL THEN RAISE EXCEPTION 'Payroll calculation tables are missing'; END IF;
 IF (SELECT count(*) FROM pg_class WHERE oid IN('public.payroll_runs'::regclass,'public.payroll_run_employee_results'::regclass,'public.payroll_run_lines'::regclass) AND relrowsecurity)<>3 THEN RAISE EXCEPTION 'Payroll calculation tables must enforce RLS'; END IF;
 IF (SELECT count(*) FROM pg_trigger WHERE tgname IN('trg_payroll_runs_immutable','trg_payroll_results_immutable','trg_payroll_lines_immutable') AND NOT tgisinternal)<>3 THEN RAISE EXCEPTION 'Payroll calculation snapshots must be immutable'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='uq_payroll_run_period') OR NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='uq_payroll_run_idempotency') THEN RAISE EXCEPTION 'Payroll run uniqueness constraints are missing'; END IF;
END $$;
ROLLBACK;
BEGIN;
DO $$
BEGIN
 IF to_regclass('public.payroll_runs') IS NULL OR to_regclass('public.payroll_run_lines') IS NULL THEN RAISE EXCEPTION 'Payroll run snapshot tables are missing'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_class WHERE oid='public.payroll_runs'::regclass AND relrowsecurity) OR NOT EXISTS(SELECT 1 FROM pg_class WHERE oid='public.payroll_run_lines'::regclass AND relrowsecurity) THEN RAISE EXCEPTION 'Payroll run tables must enforce RLS'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_payroll_run_lifecycle' AND NOT tgisinternal) OR NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_payroll_run_line_lifecycle' AND NOT tgisinternal) THEN RAISE EXCEPTION 'Payroll run lifecycle guards are missing'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='uq_payroll_line_employee') OR NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='ck_payroll_line_arithmetic') THEN RAISE EXCEPTION 'Payroll run uniqueness or arithmetic invariants are missing'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='ck_payroll_run_status') THEN RAISE EXCEPTION 'Payroll run approval/cancellation status invariant is missing'; END IF;
END $$;
ROLLBACK;

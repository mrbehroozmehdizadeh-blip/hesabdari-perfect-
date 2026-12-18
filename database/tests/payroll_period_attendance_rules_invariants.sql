BEGIN;
DO $$
BEGIN
 IF to_regclass('public.payroll_periods') IS NULL OR to_regclass('public.employee_attendance') IS NULL OR to_regclass('public.payroll_statutory_rules') IS NULL OR to_regclass('public.payroll_tax_brackets') IS NULL THEN RAISE EXCEPTION 'Payroll calendar and statutory rule tables are missing'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_class WHERE oid='public.payroll_periods'::regclass AND relrowsecurity) OR NOT EXISTS(SELECT 1 FROM pg_class WHERE oid='public.employee_attendance'::regclass AND relrowsecurity) OR NOT EXISTS(SELECT 1 FROM pg_class WHERE oid='public.payroll_statutory_rules'::regclass AND relrowsecurity) OR NOT EXISTS(SELECT 1 FROM pg_class WHERE oid='public.payroll_tax_brackets'::regclass AND relrowsecurity) THEN RAISE EXCEPTION 'Payroll calendar and statutory rule tables must enforce RLS'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_payroll_period_lifecycle' AND NOT tgisinternal) OR NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_employee_attendance_lifecycle' AND NOT tgisinternal) OR NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_payroll_statutory_rule_append_only' AND NOT tgisinternal) OR NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_payroll_tax_bracket_append_only' AND NOT tgisinternal) THEN RAISE EXCEPTION 'Payroll period, attendance or statutory immutability guards are missing'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='uq_attendance_employee_period') OR NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='uq_payroll_period_code') THEN RAISE EXCEPTION 'Payroll period and attendance uniqueness guards are missing'; END IF;
END $$;
ROLLBACK;

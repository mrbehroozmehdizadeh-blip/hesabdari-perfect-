BEGIN;
DO $$
BEGIN
 IF to_regclass('public.payroll_statutory_schedules') IS NULL OR to_regclass('public.payroll_statutory_rules') IS NULL THEN
  RAISE EXCEPTION 'Effective-dated statutory payroll configuration tables are missing';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_class WHERE oid='public.payroll_statutory_schedules'::regclass AND relrowsecurity AND relforcerowsecurity)
  OR NOT EXISTS(SELECT 1 FROM pg_class WHERE oid='public.payroll_statutory_rules'::regclass AND relrowsecurity AND relforcerowsecurity) THEN
  RAISE EXCEPTION 'Statutory payroll configuration must enforce forced tenant RLS';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_payroll_statutory_schedule_guard' AND NOT tgisinternal)
  OR NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_payroll_statutory_rule_guard' AND NOT tgisinternal) THEN
  RAISE EXCEPTION 'Statutory schedule and rule lifecycle guards are missing';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM authorization_permissions WHERE permission_code='PAYROLL_STATUTORY_READ')
  OR NOT EXISTS(SELECT 1 FROM authorization_permissions WHERE permission_code='PAYROLL_STATUTORY_MANAGE') THEN
  RAISE EXCEPTION 'Statutory payroll permissions are missing';
 END IF;
 IF EXISTS(SELECT 1 FROM payroll_statutory_schedules WHERE schedule_status<>'DRAFT' AND (published_by IS NULL OR published_at IS NULL)) THEN
  RAISE EXCEPTION 'Published schedules must preserve publication provenance';
 END IF;
END $$;
ROLLBACK;

BEGIN;
DO $$
BEGIN
 IF to_regclass('public.employee_payment_accounts') IS NULL THEN
  RAISE EXCEPTION 'Employee payment account table is missing';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_class WHERE oid='public.employee_payment_accounts'::regclass AND relrowsecurity) THEN
  RAISE EXCEPTION 'Employee payment accounts must enforce row-level security';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_indexes WHERE schemaname='public' AND indexname='uq_employee_payment_primary') THEN
  RAISE EXCEPTION 'Only one active primary payment account per employee must be enforced';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_employee_payment_account_lifecycle' AND NOT tgisinternal) THEN
  RAISE EXCEPTION 'Employee payment account append-only lifecycle guard is missing';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM authorization_permissions WHERE permission_code='PAYROLL_BANK_ACCOUNT_READ')
    OR NOT EXISTS(SELECT 1 FROM authorization_permissions WHERE permission_code='PAYROLL_BANK_ACCOUNT_MANAGE') THEN
  RAISE EXCEPTION 'Employee payment account permissions are missing';
 END IF;
END $$;
ROLLBACK;

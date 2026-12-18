BEGIN;
DO $$
BEGIN
 IF to_regclass('public.payroll_payment_batches') IS NULL OR to_regclass('public.payroll_payment_batch_lines') IS NULL THEN
  RAISE EXCEPTION 'Payroll payment batch tables are missing';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_class WHERE oid='public.payroll_payment_batches'::regclass AND relrowsecurity)
    OR NOT EXISTS(SELECT 1 FROM pg_class WHERE oid='public.payroll_payment_batch_lines'::regclass AND relrowsecurity) THEN
  RAISE EXCEPTION 'Payroll payment batch tables must enforce row-level security';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_indexes WHERE schemaname='public' AND indexname='uq_payroll_payment_run')
    OR NOT EXISTS(SELECT 1 FROM pg_indexes WHERE schemaname='public' AND indexname='uq_payroll_payment_statement_line') THEN
  RAISE EXCEPTION 'Payroll payment batches must be unique per payroll run and bank statement line';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_payroll_payment_batch_lifecycle' AND NOT tgisinternal)
    OR NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_payroll_payment_line_lifecycle' AND NOT tgisinternal) THEN
  RAISE EXCEPTION 'Payroll payment lifecycle guards are missing';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM authorization_permissions WHERE permission_code='PAYROLL_PAYMENT_MANAGE')
    OR NOT EXISTS(SELECT 1 FROM authorization_permissions WHERE permission_code='PAYROLL_PAYMENT_READ') THEN
  RAISE EXCEPTION 'Payroll payment permissions are missing';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='fk_payroll_payment_line_statement')
    OR NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='ck_payroll_payment_line_status') THEN
  RAISE EXCEPTION 'Statement evidence or payment settlement state constraints are missing';
 END IF;
END $$;
ROLLBACK;

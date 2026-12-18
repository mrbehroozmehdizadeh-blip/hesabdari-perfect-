-- Rollback-only checks for immutable employee bank-account snapshots in payroll batches.
BEGIN;
DO $$
DECLARE fn text;
BEGIN
 IF NOT EXISTS (
   SELECT 1 FROM information_schema.columns
    WHERE table_schema='public' AND table_name='payroll_payment_batch_lines'
      AND column_name='employee_payment_account_id'
 ) THEN RAISE EXCEPTION 'Payroll payment line must retain the selected employee payment-account version'; END IF;
 IF NOT EXISTS (
   SELECT 1 FROM pg_constraint
    WHERE conrelid='public.payroll_payment_batch_lines'::regclass
      AND conname='fk_payroll_payment_line_employee_account'
 ) THEN RAISE EXCEPTION 'Payroll payment account snapshot foreign key is missing'; END IF;
 SELECT pg_get_functiondef('guard_payroll_payment_line_lifecycle()'::regprocedure) INTO fn;
 IF position('EMPLOYEE_PAYMENT_ACCOUNT_ID' IN upper(fn))=0
    OR position('NEW.EMPLOYEE_PAYMENT_ACCOUNT_ID IS NULL' IN upper(fn))=0 THEN
  RAISE EXCEPTION 'Payment-line lifecycle must require and preserve its bank-account snapshot';
 END IF;
END $$;
ROLLBACK;

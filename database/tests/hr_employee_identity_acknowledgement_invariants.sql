-- Rollback-only checks for employee identity ownership of performance acknowledgements.
BEGIN;
DO $$
BEGIN
 IF NOT EXISTS(SELECT 1 FROM information_schema.columns WHERE table_name='employees' AND column_name='user_id') THEN
  RAISE EXCEPTION 'Employee identity link is missing';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_indexes WHERE indexname='uq_employee_company_user') THEN
  RAISE EXCEPTION 'An authenticated user must map to at most one employee per company';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM information_schema.columns WHERE table_name='employee_performance_reviews' AND column_name='acknowledged_by') THEN
  RAISE EXCEPTION 'Performance acknowledgement actor is not persisted';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='ck_performance_review_lifecycle') THEN
  RAISE EXCEPTION 'Performance review lifecycle metadata constraint is missing';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM authorization_permissions WHERE permission_code='HR_PERFORMANCE_ACKNOWLEDGE') THEN
  RAISE EXCEPTION 'Employee acknowledgement permission is missing';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM role_permissions WHERE role_code='FINANCE_VIEWER' AND permission_code='HR_PERFORMANCE_ACKNOWLEDGE') THEN
  RAISE EXCEPTION 'Employee self-acknowledgement must be available to a viewer member';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_employee_performance_review_guard' AND NOT tgisinternal) THEN
  RAISE EXCEPTION 'Performance review trigger must enforce acknowledgement metadata';
 END IF;
END $$;
ROLLBACK;

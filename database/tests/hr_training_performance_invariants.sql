-- Rollback-only HR development and performance governance invariants.
BEGIN;
DO $$
BEGIN
 IF NOT EXISTS(SELECT 1 FROM pg_policies WHERE tablename='employee_training_courses' AND policyname='tenant_isolation_employee_training_courses') THEN
  RAISE EXCEPTION 'Training courses must be tenant isolated';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_policies WHERE tablename='employee_training_enrollments' AND policyname='tenant_isolation_employee_training_enrollments') THEN
  RAISE EXCEPTION 'Training enrollments must be tenant isolated';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_policies WHERE tablename='employee_performance_reviews' AND policyname='tenant_isolation_employee_performance_reviews') THEN
  RAISE EXCEPTION 'Performance reviews must be tenant isolated';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_employee_training_enrollment_guard' AND NOT tgisinternal) THEN
  RAISE EXCEPTION 'Training enrollment lifecycle guard is missing';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_employee_performance_review_guard' AND NOT tgisinternal) THEN
  RAISE EXCEPTION 'Performance review governance guard is missing';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='ck_performance_review_separation') THEN
  RAISE EXCEPTION 'Performance review self-review must be prohibited';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='ck_training_enrollment_lifecycle') THEN
  RAISE EXCEPTION 'Training completion metadata constraint is missing';
 END IF;
 IF EXISTS(SELECT 1 FROM pg_class WHERE relname IN('employee_training_courses','employee_training_enrollments','employee_performance_reviews') AND (NOT relrowsecurity OR NOT relforcerowsecurity)) THEN
  RAISE EXCEPTION 'HR development tables must force tenant RLS';
 END IF;
END $$;
ROLLBACK;

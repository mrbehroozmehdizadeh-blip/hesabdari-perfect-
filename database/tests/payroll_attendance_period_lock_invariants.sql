-- Rollback-only checks for serialized attendance and payroll-period lifecycle.
BEGIN;
DO $$
BEGIN
 IF NOT EXISTS (
   SELECT 1 FROM pg_trigger
    WHERE tgname='trg_00_payroll_attendance_period_lock'
      AND tgrelid='public.employee_attendance'::regclass
      AND NOT tgisinternal
 ) THEN
  RAISE EXCEPTION 'Attendance writes must lock the parent payroll period';
 END IF;
 IF position('FOR UPDATE' IN upper(pg_get_functiondef('lock_payroll_period_for_attendance()'::regprocedure)))=0 THEN
  RAISE EXCEPTION 'Attendance period lock must be transaction-scoped';
 END IF;
END $$;
ROLLBACK;

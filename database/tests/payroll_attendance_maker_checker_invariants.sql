-- Rollback-only checks for attendance maker-checker separation.
BEGIN;
DO $$
BEGIN
 IF NOT EXISTS (
   SELECT 1 FROM pg_trigger
    WHERE tgname='trg_01_payroll_attendance_maker_checker'
      AND tgrelid='public.employee_attendance'::regclass
      AND NOT tgisinternal
 ) THEN
  RAISE EXCEPTION 'Attendance approval must enforce maker-checker separation';
 END IF;
 IF position('NEW.approved_by=OLD.created_by' IN pg_get_functiondef('guard_payroll_attendance_maker_checker()'::regprocedure))=0 THEN
  RAISE EXCEPTION 'Attendance maker cannot approve their own record';
 END IF;
END $$;
ROLLBACK;

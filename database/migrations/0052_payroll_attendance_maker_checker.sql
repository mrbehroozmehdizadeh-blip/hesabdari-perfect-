-- Enforce independent approval for attendance records that feed payroll.
BEGIN;
CREATE OR REPLACE FUNCTION guard_payroll_attendance_maker_checker() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
 IF OLD.attendance_status='DRAFT' AND NEW.attendance_status='APPROVED'
    AND NEW.approved_by=OLD.created_by THEN
  RAISE EXCEPTION 'Attendance maker cannot approve their own attendance record';
 END IF;
 RETURN NEW;
END $$;
DROP TRIGGER IF EXISTS trg_01_payroll_attendance_maker_checker ON employee_attendance;
CREATE TRIGGER trg_01_payroll_attendance_maker_checker
 BEFORE UPDATE ON employee_attendance
 FOR EACH ROW EXECUTE FUNCTION guard_payroll_attendance_maker_checker();
COMMIT;

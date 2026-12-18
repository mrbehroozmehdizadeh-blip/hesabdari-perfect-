-- Serialize attendance writes with payroll calculation and period closure.
-- Payroll calculation and period closure lock the parent period row; this trigger
-- takes the same lock before an attendance row can be inserted or approved.
BEGIN;
CREATE OR REPLACE FUNCTION lock_payroll_period_for_attendance() RETURNS trigger
LANGUAGE plpgsql AS $$
DECLARE v_status varchar(8);
BEGIN
 SELECT period_status INTO v_status
   FROM payroll_periods
  WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id AND id=NEW.payroll_period_id
  FOR UPDATE;
 IF NOT FOUND OR v_status<>'OPEN' THEN
  RAISE EXCEPTION 'Attendance can only be changed while its payroll period is open';
 END IF;
 RETURN NEW;
END $$;
DROP TRIGGER IF EXISTS trg_00_payroll_attendance_period_lock ON employee_attendance;
CREATE TRIGGER trg_00_payroll_attendance_period_lock
 BEFORE INSERT OR UPDATE ON employee_attendance
 FOR EACH ROW EXECUTE FUNCTION lock_payroll_period_for_attendance();
COMMIT;

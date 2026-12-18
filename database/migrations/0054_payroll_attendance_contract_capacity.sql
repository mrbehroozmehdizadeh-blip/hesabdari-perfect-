-- Bound attendance to the portion of a payroll period covered by its contract.
BEGIN;
CREATE OR REPLACE FUNCTION guard_payroll_attendance_contract_capacity()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
 period_start date;
 period_end date;
 contract_start date;
 contract_end date;
 monthly_days numeric(6,2);
 monthly_hours numeric(8,2);
 active_calendar_days numeric;
 period_calendar_days numeric;
 max_days numeric(6,2);
 max_hours numeric(8,2);
BEGIN
 SELECT p.period_start,p.period_end,c.start_date,c.end_date,
        c.work_days_per_month,c.work_hours_per_month
   INTO period_start,period_end,contract_start,contract_end,monthly_days,monthly_hours
   FROM payroll_periods p
   JOIN employment_contracts c
     ON c.tenant_id=p.tenant_id AND c.company_id=p.company_id
  WHERE p.tenant_id=NEW.tenant_id AND p.company_id=NEW.company_id
    AND p.id=NEW.payroll_period_id AND c.id=NEW.contract_id
    AND c.employee_id=NEW.employee_id
  FOR KEY SHARE OF c;
 IF NOT FOUND THEN
  RAISE EXCEPTION 'Attendance contract and payroll period do not match';
 END IF;
 active_calendar_days :=
   LEAST(period_end,COALESCE(contract_end,period_end))
   - GREATEST(period_start,contract_start) + 1;
 period_calendar_days := period_end-period_start+1;
 IF active_calendar_days<=0 OR period_calendar_days<=0 THEN
  RAISE EXCEPTION 'Employment contract does not overlap the payroll period';
 END IF;
 max_days := round(monthly_days*active_calendar_days/period_calendar_days,2);
 max_hours := round(monthly_hours*active_calendar_days/period_calendar_days,2);
 IF NEW.worked_days+NEW.paid_leave_days+NEW.unpaid_leave_days>max_days THEN
  RAISE EXCEPTION 'Attendance days exceed the contract-covered portion of the payroll period';
 END IF;
 IF NEW.worked_hours>max_hours THEN
  RAISE EXCEPTION 'Regular worked hours exceed the contract-covered portion of the payroll period';
 END IF;
 RETURN NEW;
END $$;
DROP TRIGGER IF EXISTS trg_02_payroll_attendance_contract_capacity ON employee_attendance;
CREATE TRIGGER trg_02_payroll_attendance_contract_capacity
 BEFORE INSERT OR UPDATE ON employee_attendance
 FOR EACH ROW EXECUTE FUNCTION guard_payroll_attendance_contract_capacity();
COMMIT;

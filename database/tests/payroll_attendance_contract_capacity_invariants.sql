-- Rollback-only checks for prorated attendance capacity on partial contracts.
BEGIN;
DO $$
DECLARE fn text;
BEGIN
 IF NOT EXISTS (
   SELECT 1 FROM pg_trigger
    WHERE tgname='trg_02_payroll_attendance_contract_capacity'
      AND tgrelid='public.employee_attendance'::regclass
      AND NOT tgisinternal
 ) THEN RAISE EXCEPTION 'Attendance must enforce contract-covered period capacity'; END IF;
 SELECT pg_get_functiondef('guard_payroll_attendance_contract_capacity()'::regprocedure) INTO fn;
 IF position('CONTRACT_START' IN upper(fn))=0
    OR position('CONTRACT_END' IN upper(fn))=0
    OR position('WORKED_HOURS' IN upper(fn))=0
    OR position('ACTIVE_CALENDAR_DAYS' IN upper(fn))=0 THEN
  RAISE EXCEPTION 'Attendance capacity must be prorated by contract overlap';
 END IF;
END $$;
ROLLBACK;

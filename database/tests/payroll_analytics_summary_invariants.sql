BEGIN;
DO $$
BEGIN
 IF to_regclass('public.ix_payroll_runs_analytics_summary') IS NULL THEN
  RAISE EXCEPTION 'Payroll analytics covering index is missing';
 END IF;
 IF NOT has_table_privilege('samaneh_runtime','public.payroll_runs','SELECT')
    OR NOT has_table_privilege('samaneh_runtime','public.payroll_periods','SELECT') THEN
  RAISE EXCEPTION 'Runtime role cannot read payroll summary sources';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM role_permissions WHERE role_code='FINANCE_ADMIN' AND permission_code='PAYROLL_READ')
    OR NOT EXISTS(SELECT 1 FROM role_permissions WHERE role_code='FINANCE_ACCOUNTANT' AND permission_code='PAYROLL_READ')
    OR EXISTS(SELECT 1 FROM role_permissions WHERE role_code='FINANCE_VIEWER' AND permission_code='PAYROLL_READ') THEN
  RAISE EXCEPTION 'Payroll reporting permission grants are not least-privilege';
 END IF;
 IF NOT EXISTS(
  SELECT 1 FROM pg_constraint
   WHERE conname='ck_analytics_kpi_measure'
     AND pg_get_constraintdef(oid) LIKE '%gross_earnings%'
     AND pg_get_constraintdef(oid) LIKE '%employee_count%'
 ) THEN RAISE EXCEPTION 'KPI measure constraint does not allow payroll summary measures'; END IF;
END $$;
ROLLBACK;

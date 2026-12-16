BEGIN;
DO $$
BEGIN
 IF to_regclass('public.employees') IS NULL OR to_regclass('public.employment_contracts') IS NULL OR to_regclass('public.payroll_components') IS NULL OR to_regclass('public.employee_salary_components') IS NULL THEN RAISE EXCEPTION 'Payroll foundation tables are missing'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_class WHERE oid='public.employees'::regclass AND relrowsecurity) OR NOT EXISTS(SELECT 1 FROM pg_class WHERE oid='public.employment_contracts'::regclass AND relrowsecurity) OR NOT EXISTS(SELECT 1 FROM pg_class WHERE oid='public.payroll_components'::regclass AND relrowsecurity) OR NOT EXISTS(SELECT 1 FROM pg_class WHERE oid='public.employee_salary_components'::regclass AND relrowsecurity) THEN RAISE EXCEPTION 'Payroll foundation tables must enforce RLS'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_employment_contract_lifecycle' AND NOT tgisinternal) OR NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_employee_salary_component_lifecycle' AND NOT tgisinternal) THEN RAISE EXCEPTION 'Payroll contract and salary assignment lifecycle guards are missing'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_indexes WHERE indexname='uq_employee_active_contract') OR NOT EXISTS(SELECT 1 FROM pg_indexes WHERE indexname='uq_active_employee_salary_component') THEN RAISE EXCEPTION 'Payroll active contract/component uniqueness guards are missing'; END IF;
 IF NOT EXISTS(SELECT 1 FROM authorization_permissions WHERE permission_code='PAYROLL_READ') OR NOT EXISTS(SELECT 1 FROM authorization_permissions WHERE permission_code='PAYROLL_MANAGE') OR NOT EXISTS(SELECT 1 FROM role_permissions WHERE role_code='FINANCE_ACCOUNTANT' AND permission_code='PAYROLL_MANAGE') THEN RAISE EXCEPTION 'Payroll permissions are missing'; END IF;
END $$;
ROLLBACK;

BEGIN;
DO $$
BEGIN
 IF to_regclass('public.ix_invoice_documents_analytics_aging') IS NULL
    OR to_regclass('public.ix_invoice_settlements_analytics_aging') IS NULL THEN
  RAISE EXCEPTION 'Invoice aging analytics indexes are missing';
 END IF;
 IF NOT has_table_privilege('samaneh_runtime','public.invoice_documents','SELECT')
    OR NOT has_table_privilege('samaneh_runtime','public.invoice_settlements','SELECT') THEN
  RAISE EXCEPTION 'Runtime role cannot read invoice aging source tables';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM role_permissions WHERE role_code='FINANCE_ADMIN' AND permission_code='INVOICES_READ')
    OR NOT EXISTS(SELECT 1 FROM role_permissions WHERE role_code='FINANCE_ACCOUNTANT' AND permission_code='INVOICES_READ')
    OR NOT EXISTS(SELECT 1 FROM role_permissions WHERE role_code='FINANCE_VIEWER' AND permission_code='INVOICES_READ') THEN
  RAISE EXCEPTION 'Invoice read permissions are not granted to the expected finance roles';
 END IF;
 IF NOT EXISTS(
  SELECT 1 FROM pg_constraint
   WHERE conname='ck_analytics_kpi_measure'
     AND pg_get_constraintdef(oid) LIKE '%outstanding_amount%'
     AND pg_get_constraintdef(oid) LIKE '%invoice_count%'
 ) THEN RAISE EXCEPTION 'KPI measure constraint does not allow invoice aging measures'; END IF;
END $$;
ROLLBACK;

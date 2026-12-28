-- Rollback-only checks for the inventory analytics source access path.
BEGIN;
DO $$
BEGIN
 IF to_regclass('public.ix_inventory_documents_reporting_date') IS NULL THEN
  RAISE EXCEPTION 'Historical inventory reporting document index is missing';
 END IF;
 IF to_regclass('public.ix_inventory_movements_reporting_document') IS NULL THEN
  RAISE EXCEPTION 'Inventory reporting movement covering index is missing';
 END IF;
 IF NOT has_table_privilege('samaneh_runtime','public.inventory_stock_movements','SELECT')
    OR NOT has_table_privilege('samaneh_runtime','public.inventory_documents','SELECT')
    OR NOT has_table_privilege('samaneh_runtime','public.inventory_items','SELECT')
    OR NOT has_table_privilege('samaneh_runtime','public.inventory_warehouses','SELECT') THEN
  RAISE EXCEPTION 'Runtime role cannot read all inventory reporting source tables';
 END IF;
 IF NOT EXISTS(
  SELECT 1 FROM role_permissions
   WHERE role_code='FINANCE_ACCOUNTANT' AND permission_code='INVENTORY_READ'
 ) THEN
  RAISE EXCEPTION 'Finance accountant lacks inventory read permission required by inventory reports';
 END IF;
END $$;
ROLLBACK;

BEGIN;
DO $$
BEGIN
 IF to_regclass('public.production_account_mappings') IS NULL OR to_regclass('public.production_wip_batches') IS NULL OR to_regclass('public.production_wip_events') IS NULL THEN RAISE EXCEPTION 'Production WIP accounting tables are missing'; END IF;
 IF to_regclass('public.inventory_stock_value_adjustments') IS NULL THEN RAISE EXCEPTION 'Inventory stock value adjustment table is missing'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_class WHERE oid='public.production_wip_batches'::regclass AND relrowsecurity) OR NOT EXISTS(SELECT 1 FROM pg_class WHERE oid='public.production_wip_events'::regclass AND relrowsecurity) OR NOT EXISTS(SELECT 1 FROM pg_class WHERE oid='public.inventory_stock_value_adjustments'::regclass AND relrowsecurity) THEN RAISE EXCEPTION 'WIP and inventory value adjustment tables must enforce RLS'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_prod_wip_batch_guard' AND NOT tgisinternal) OR NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_prod_wip_event_append_only' AND NOT tgisinternal) OR NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_inventory_value_adjustment_append_only' AND NOT tgisinternal) THEN RAISE EXCEPTION 'WIP lifecycle or append-only guards are missing'; END IF;
 IF NOT EXISTS(SELECT 1 FROM information_schema.columns WHERE table_name='journal_entries' AND column_name='source_production_wip_event_id') OR NOT EXISTS(SELECT 1 FROM pg_indexes WHERE indexname='uq_journal_source_production_wip_event') THEN RAISE EXCEPTION 'Journal WIP provenance is missing'; END IF;
 IF NOT EXISTS(SELECT 1 FROM authorization_permissions WHERE permission_code='PRODUCTION_WIP_READ') OR NOT EXISTS(SELECT 1 FROM authorization_permissions WHERE permission_code='PRODUCTION_WIP_MANAGE') OR NOT EXISTS(SELECT 1 FROM role_permissions WHERE role_code='FINANCE_ACCOUNTANT' AND permission_code='PRODUCTION_WIP_MANAGE') THEN RAISE EXCEPTION 'Production WIP permissions are missing'; END IF;
END $$;
ROLLBACK;

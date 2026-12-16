BEGIN;
DO $$
BEGIN
 IF NOT EXISTS(SELECT 1 FROM information_schema.columns WHERE table_name='production_reservations' AND column_name='consumed_quantity') THEN RAISE EXCEPTION 'Reservation consumed quantity column is missing'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='ck_production_reservation_consumed') THEN RAISE EXCEPTION 'Reservation consumed quantity bound is missing'; END IF;
 IF to_regclass('public.production_material_consumption_batches') IS NULL OR to_regclass('public.production_material_consumption_lines') IS NULL THEN RAISE EXCEPTION 'Production material consumption tables are missing'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_class WHERE oid='public.production_material_consumption_batches'::regclass AND relrowsecurity) OR NOT EXISTS(SELECT 1 FROM pg_class WHERE oid='public.production_material_consumption_lines'::regclass AND relrowsecurity) THEN RAISE EXCEPTION 'Production material consumption tables must enforce RLS'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_prod_material_batch_append_only' AND NOT tgisinternal) OR NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_prod_material_line_append_only' AND NOT tgisinternal) THEN RAISE EXCEPTION 'Production material consumption append-only guards are missing'; END IF;
 IF NOT EXISTS(SELECT 1 FROM authorization_permissions WHERE permission_code='PRODUCTION_MATERIAL_CONSUME') OR NOT EXISTS(SELECT 1 FROM role_permissions WHERE role_code='FINANCE_ACCOUNTANT' AND permission_code='PRODUCTION_MATERIAL_CONSUME') THEN RAISE EXCEPTION 'Production material consumption permission is missing'; END IF;
END $$;
ROLLBACK;

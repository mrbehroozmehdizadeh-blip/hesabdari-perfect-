BEGIN;
DO $$
BEGIN
 IF NOT EXISTS(SELECT 1 FROM information_schema.columns WHERE table_name='production_execution_runs' AND column_name='completed_at')
  OR NOT EXISTS(SELECT 1 FROM information_schema.columns WHERE table_name='production_execution_runs' AND column_name='good_quantity')
 THEN RAISE EXCEPTION 'Production completion fields are missing'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='ck_production_execution_completion') THEN RAISE EXCEPTION 'Production completion state invariant is missing'; END IF;
 IF to_regclass('public.production_finished_goods_receipts') IS NULL THEN RAISE EXCEPTION 'Finished goods receipt table is missing'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_class WHERE oid='public.production_finished_goods_receipts'::regclass AND relrowsecurity) THEN RAISE EXCEPTION 'Finished goods receipts must enforce RLS'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_prod_finished_receipt_append_only' AND NOT tgisinternal) THEN RAISE EXCEPTION 'Finished goods receipt append-only guard is missing'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='ck_production_execution_event_type') THEN RAISE EXCEPTION 'Completed production event type is missing'; END IF;
 IF NOT EXISTS(SELECT 1 FROM authorization_permissions WHERE permission_code='PRODUCTION_FINISH') OR NOT EXISTS(SELECT 1 FROM role_permissions WHERE role_code='FINANCE_ACCOUNTANT' AND permission_code='PRODUCTION_FINISH') THEN RAISE EXCEPTION 'Production finish permission is missing'; END IF;
END $$;
ROLLBACK;

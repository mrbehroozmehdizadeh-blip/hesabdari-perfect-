BEGIN;
DO $$
BEGIN
 IF to_regclass('public.production_order_actual_costs') IS NULL THEN RAISE EXCEPTION 'Production actual cost link table is missing'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_class WHERE oid='public.production_order_actual_costs'::regclass AND relrowsecurity) THEN RAISE EXCEPTION 'Production actual cost links must enforce RLS'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_prod_actual_cost_append_only' AND NOT tgisinternal) THEN RAISE EXCEPTION 'Production actual cost links must be append-only'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='ck_prod_actual_cost_class') OR NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='uq_prod_actual_cost_idempotency') THEN RAISE EXCEPTION 'Production actual cost class or idempotency constraints are missing'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='fk_prod_actual_cost_transaction') OR NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='fk_prod_actual_cost_journal') THEN RAISE EXCEPTION 'Production actual cost provenance foreign keys are missing'; END IF;
END $$;
ROLLBACK;

BEGIN;
DO $$
BEGIN
 IF to_regclass('public.production_cost_variance_snapshots') IS NULL THEN RAISE EXCEPTION 'Production cost variance snapshot table is missing'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_class WHERE oid='public.production_cost_variance_snapshots'::regclass AND relrowsecurity) THEN RAISE EXCEPTION 'Production cost variance snapshots must enforce RLS'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_prod_variance_snapshot_append_only' AND NOT tgisinternal) THEN RAISE EXCEPTION 'Production cost variance snapshots must be append-only'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='uq_prod_variance_wip') OR NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='uq_prod_variance_idempotency') THEN RAISE EXCEPTION 'Variance snapshot uniqueness constraints are missing'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='fk_prod_variance_wip') THEN RAISE EXCEPTION 'Variance snapshot must link to the applied WIP batch'; END IF;
END $$;
ROLLBACK;

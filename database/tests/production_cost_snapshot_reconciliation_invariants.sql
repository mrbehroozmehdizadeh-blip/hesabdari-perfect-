-- Batch 38: verify database-enforced reconciliation for production variance snapshots.
BEGIN;
DO $$
DECLARE
  definition text;
  trigger_function text;
BEGIN
  IF to_regclass('public.production_cost_variance_snapshots') IS NULL
     OR to_regclass('public.production_wip_batches') IS NULL
     OR to_regclass('public.production_finished_goods_receipts') IS NULL THEN
    RAISE EXCEPTION 'Production variance reconciliation source tables are missing';
  END IF;

  SELECT pg_get_functiondef(p.oid)
    INTO definition
    FROM pg_proc p
    JOIN pg_namespace n ON n.oid = p.pronamespace
   WHERE n.nspname = 'public'
     AND p.proname = 'guard_production_cost_variance_snapshot_reconciled';

  IF definition IS NULL THEN
    RAISE EXCEPTION 'Production variance reconciliation trigger function is missing';
  END IF;

  FOREACH trigger_function IN ARRAY ARRAY[
    'wip_execution_run_id',
    'wip_material_cost',
    'wip_labor_cost',
    'wip_overhead_cost',
    'wip_total_cost',
    'planned_material_cost',
    'planned_quantity',
    'good_quantity',
    'scrap_quantity',
    'yield_rate',
    'actual_unit_cost'
  ] LOOP
    IF position(trigger_function IN definition) = 0 THEN
      RAISE EXCEPTION 'Production variance reconciliation is missing source field %', trigger_function;
    END IF;
  END LOOP;

  IF NOT EXISTS (
    SELECT 1
      FROM pg_trigger t
      JOIN pg_class c ON c.oid = t.tgrelid
      JOIN pg_proc p ON p.oid = t.tgfoid
     WHERE c.oid = 'public.production_cost_variance_snapshots'::regclass
       AND t.tgname = 'trg_prod_variance_snapshot_append_only'
       AND NOT t.tgisinternal
       AND p.proname = 'guard_production_cost_variance_snapshot_reconciled'
  ) THEN
    RAISE EXCEPTION 'Production variance snapshot reconciliation trigger is not attached';
  END IF;
END $$;
ROLLBACK;

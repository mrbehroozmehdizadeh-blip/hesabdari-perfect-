-- Batch 38: verify database-enforced reconciliation for production variance snapshots.
BEGIN;
DO $$
DECLARE
  definition text;
  trigger_type integer;
BEGIN
  IF to_regclass('public.production_cost_variance_snapshots') IS NULL
     OR to_regclass('public.production_wip_batches') IS NULL
     OR to_regclass('public.production_finished_goods_receipts') IS NULL
     OR to_regclass('public.production_orders') IS NULL THEN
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

  FOREACH definition IN ARRAY ARRAY[
    'TG_OP <> ''INSERT''',
    'source_record.batch_status <> ''APPLIED''',
    'NEW.execution_run_id IS DISTINCT FROM source_record.wip_execution_run_id',
    'NEW.planned_output_quantity IS DISTINCT FROM source_record.planned_quantity',
    'NEW.total_actual_manufacturing_cost IS DISTINCT FROM source_record.wip_total_cost',
    'NEW.good_output_quantity IS DISTINCT FROM source_record.good_quantity',
    'NEW.material_cost_variance IS DISTINCT FROM',
    'NEW.output_quantity_variance IS DISTINCT FROM',
    'round(source_record.good_quantity',
    'round(source_record.wip_total_cost'
  ] LOOP
    IF position(definition IN (
      SELECT pg_get_functiondef(p.oid)
        FROM pg_proc p
        JOIN pg_namespace n ON n.oid = p.pronamespace
       WHERE n.nspname = 'public'
         AND p.proname = 'guard_production_cost_variance_snapshot_reconciled'
    )) = 0 THEN
      RAISE EXCEPTION 'Production variance reconciliation is missing required guard: %', definition;
    END IF;
  END LOOP;

  SELECT t.tgtype
    INTO trigger_type
    FROM pg_trigger t
    JOIN pg_class c ON c.oid = t.tgrelid
    JOIN pg_proc p ON p.oid = t.tgfoid
   WHERE c.oid = 'public.production_cost_variance_snapshots'::regclass
     AND t.tgname = 'trg_prod_variance_snapshot_append_only'
     AND NOT t.tgisinternal
     AND t.tgenabled <> 'D'
     AND p.proname = 'guard_production_cost_variance_snapshot_reconciled';

  -- Row-level BEFORE INSERT OR UPDATE OR DELETE trigger: 1 + 4 + 16 + 8 = 29.
  IF trigger_type IS DISTINCT FROM 29 THEN
    RAISE EXCEPTION 'Production variance snapshot trigger must guard row INSERT, UPDATE and DELETE';
  END IF;

  IF NOT (SELECT relrowsecurity FROM pg_class WHERE oid='public.production_cost_variance_snapshots'::regclass) THEN
    RAISE EXCEPTION 'Production variance snapshot row-level security is disabled';
  END IF;

  IF NOT EXISTS (
    SELECT 1 FROM pg_policies
     WHERE schemaname='public'
       AND tablename='production_cost_variance_snapshots'
       AND policyname='tenant_prod_variance_snapshots'
  ) THEN
    RAISE EXCEPTION 'Production variance snapshot tenant policy is missing';
  END IF;
END $$;
ROLLBACK;

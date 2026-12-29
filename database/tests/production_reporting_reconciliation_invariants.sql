-- Stage 8 Batch 37: structural reconciliation and source-lineage invariants.
-- Rollback-only: verifies that production cost sources cannot lose their accounting provenance.
BEGIN;
DO $production_reconciliation$
DECLARE
  required_table text;
  required_tables text[] := ARRAY[
    'production_order_actual_costs',
    'production_wip_batches',
    'production_wip_events',
    'production_cost_variance_snapshots',
    'cost_transactions',
    'journal_entries',
    'general_ledger_lines'
  ];
  relation_name text;
  required_rls text[] := ARRAY[
    'production_order_actual_costs',
    'production_wip_batches',
    'production_wip_events',
    'production_cost_variance_snapshots'
  ];
  constraint_name text;
  constraint_definition text;
BEGIN
  FOREACH required_table IN ARRAY required_tables LOOP
    IF to_regclass('public.' || required_table) IS NULL THEN
      RAISE EXCEPTION 'Production reconciliation source table % is missing', required_table;
    END IF;
  END LOOP;

  FOREACH relation_name IN ARRAY required_rls LOOP
    IF NOT EXISTS (
      SELECT 1 FROM pg_class
       WHERE oid = to_regclass('public.' || relation_name)
         AND relrowsecurity
    ) THEN
      RAISE EXCEPTION 'Production reconciliation table % must enforce row-level security', relation_name;
    END IF;
  END LOOP;

  -- Actual labor/overhead links must retain same-tenant/company references
  -- to the originating order, execution run, cost transaction and journal entry.
  FOREACH constraint_name IN ARRAY ARRAY[
    'fk_prod_actual_cost_order',
    'fk_prod_actual_cost_run',
    'fk_prod_actual_cost_transaction',
    'fk_prod_actual_cost_journal',
    'uq_prod_actual_cost_transaction',
    'uq_prod_actual_cost_journal'
  ] LOOP
    IF NOT EXISTS (
      SELECT 1 FROM pg_constraint WHERE conname = constraint_name
    ) THEN
      RAISE EXCEPTION 'Production actual-cost provenance constraint % is missing', constraint_name;
    END IF;
  END LOOP;

  -- WIP must retain a journal-linked, unique accounting event per event type.
  FOREACH constraint_name IN ARRAY ARRAY[
    'fk_prod_wip_event_batch',
    'fk_prod_wip_event_journal',
    'uq_prod_wip_event_journal',
    'fk_journal_source_production_wip_event'
  ] LOOP
    IF NOT EXISTS (
      SELECT 1 FROM pg_constraint WHERE conname = constraint_name
    ) THEN
      RAISE EXCEPTION 'Production WIP journal provenance constraint % is missing', constraint_name;
    END IF;
  END LOOP;

  -- Batch 41 replaces the former all-event unique constraint with partial
  -- unique indexes: one original event per type and one reversal per source.
  IF NOT EXISTS (
    SELECT 1 FROM pg_indexes
     WHERE schemaname='public'
       AND indexname='uq_prod_wip_original_event_type'
  ) OR NOT EXISTS (
    SELECT 1 FROM pg_indexes
     WHERE schemaname='public'
       AND indexname='uq_prod_wip_event_reversed_once'
  ) THEN
    RAISE EXCEPTION 'Production WIP original/reversal uniqueness indexes are missing';
  END IF;

  IF NOT EXISTS (
    SELECT 1 FROM pg_indexes
     WHERE schemaname='public'
       AND indexname='uq_journal_source_production_wip_event'
  ) THEN
    RAISE EXCEPTION 'Unique journal-to-WIP source index is missing';
  END IF;

  -- The journal source-origin guard must include the WIP event field.
  SELECT pg_get_constraintdef(oid) INTO constraint_definition
    FROM pg_constraint
   WHERE conrelid='public.journal_entries'::regclass
     AND conname='ck_journal_single_source_origin';
  IF constraint_definition IS NULL
     OR position('source_production_wip_event_id' IN constraint_definition)=0 THEN
    RAISE EXCEPTION 'Journal single-source-origin guard does not include production WIP provenance';
  END IF;

  -- Final variance snapshots must be tied to the same WIP batch and remain immutable.
  IF NOT EXISTS (
    SELECT 1 FROM pg_constraint
     WHERE conrelid='public.production_cost_variance_snapshots'::regclass
       AND conname='fk_prod_variance_wip'
  ) THEN
    RAISE EXCEPTION 'Cost variance snapshot is not linked to its WIP batch';
  END IF;
  IF NOT EXISTS (
    SELECT 1 FROM pg_trigger
     WHERE tgrelid='public.production_cost_variance_snapshots'::regclass
       AND tgname='trg_prod_variance_snapshot_append_only'
       AND NOT tgisinternal
  ) THEN
    RAISE EXCEPTION 'Cost variance snapshot append-only guard is missing';
  END IF;

  -- The cost-source links and WIP events must not be mutable after creation.
  IF NOT EXISTS (
    SELECT 1 FROM pg_trigger
     WHERE tgrelid='public.production_order_actual_costs'::regclass
       AND tgname='trg_prod_actual_cost_append_only'
       AND NOT tgisinternal
  ) OR NOT EXISTS (
    SELECT 1 FROM pg_trigger
     WHERE tgrelid='public.production_wip_events'::regclass
       AND tgname='trg_prod_wip_event_append_only'
       AND NOT tgisinternal
  ) THEN
    RAISE EXCEPTION 'Append-only production cost lineage guards are missing';
  END IF;
END
$production_reconciliation$;
ROLLBACK;

-- Batch 39: WIP must reconcile to posted material consumption and actual-cost journals.
BEGIN;
DO $$
DECLARE
  definition text;
  required_clause text;
  trigger_type integer;
BEGIN
  SELECT pg_get_functiondef(p.oid) INTO definition
    FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace
   WHERE n.nspname='public' AND p.proname='guard_production_wip_batch_transition';

  IF definition IS NULL THEN
    RAISE EXCEPTION 'WIP source reconciliation guard is missing';
  END IF;

  FOREACH required_clause IN ARRAY ARRAY[
    'production_material_consumption_batches',
    'production_material_consumption_lines',
    'd.document_status=''POSTED''',
    'd.document_type=''ISSUE''',
    'material_source_total IS DISTINCT FROM NEW.material_cost',
    'production_order_actual_costs',
    'j.source_cost_transaction_id=ct.id',
    'j.entry_status=''POSTED''',
    'labor_source_total IS DISTINCT FROM NEW.labor_cost',
    'overhead_source_total IS DISTINCT FROM NEW.overhead_cost',
    'a.inventory_document_id=NEW.inventory_document_id',
    'a.quantity_on_hand=NEW.stock_quantity_snapshot'
  ] LOOP
    IF position(required_clause IN definition)=0 THEN
      RAISE EXCEPTION 'WIP source reconciliation is missing guard: %',required_clause;
    END IF;
  END LOOP;

  SELECT t.tgtype INTO trigger_type
    FROM pg_trigger t
    JOIN pg_class c ON c.oid=t.tgrelid
    JOIN pg_proc p ON p.oid=t.tgfoid
   WHERE c.oid='public.production_wip_batches'::regclass
     AND t.tgname='trg_prod_wip_batch_guard'
     AND p.proname='guard_production_wip_batch_transition'
     AND NOT t.tgisinternal AND t.tgenabled<>'D';

  IF trigger_type IS DISTINCT FROM 31 THEN
    RAISE EXCEPTION 'WIP source reconciliation must remain protected by a row-level BEFORE INSERT UPDATE DELETE trigger';
  END IF;

  IF NOT (SELECT relrowsecurity FROM pg_class WHERE oid='public.production_wip_batches'::regclass) THEN
    RAISE EXCEPTION 'WIP batch tenant row-level security is disabled';
  END IF;
END $$;
ROLLBACK;

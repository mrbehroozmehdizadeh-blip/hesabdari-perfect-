-- Batch 40: fiscal-period and source-event provenance checks for applied WIP.
BEGIN;
DO $$
DECLARE
  definition text;
  required_clause text;
  trigger_type integer;
BEGIN
  SELECT pg_get_functiondef(p.oid) INTO definition
    FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace
   WHERE n.nspname='public' AND p.proname='guard_production_wip_period_provenance';

  IF definition IS NULL THEN
    RAISE EXCEPTION 'WIP period provenance guard is missing';
  END IF;

  FOREACH required_clause IN ARRAY ARRAY[
    'ct.fiscal_period_id',
    'j.fiscal_period_id IS DISTINCT FROM ct.fiscal_period_id',
    'j.source_cost_transaction_id IS DISTINCT FROM ct.id',
    'j.source_production_wip_event_id IS DISTINCT FROM e.id',
    'j.entry_status <> ''POSTED''',
    'event_count <> 2',
    'event_total IS DISTINCT FROM NEW.total_cost',
    'e.event_type=''ACCUMULATION''',
    'e.event_type=''COMPLETION'''
  ] LOOP
    IF position(required_clause IN definition)=0 THEN
      RAISE EXCEPTION 'WIP period provenance guard is missing clause: %',required_clause;
    END IF;
  END LOOP;

  SELECT t.tgtype INTO trigger_type
    FROM pg_trigger t
    JOIN pg_class c ON c.oid=t.tgrelid
    JOIN pg_proc p ON p.oid=t.tgfoid
   WHERE c.oid='public.production_wip_batches'::regclass
     AND t.tgname='trg_prod_wip_period_provenance'
     AND p.proname='guard_production_wip_period_provenance'
     AND NOT t.tgisinternal AND t.tgenabled<>'D';

  -- Row-level BEFORE UPDATE trigger = ROW(1) + BEFORE(2) + UPDATE(16) = 19.
  IF trigger_type IS DISTINCT FROM 19 THEN
    RAISE EXCEPTION 'WIP period provenance must be enforced by an active row-level BEFORE UPDATE trigger';
  END IF;
END $$;
ROLLBACK;

-- Stage 8 Batch 40: enforce fiscal-period and source-event provenance for applied production WIP.
BEGIN;

CREATE OR REPLACE FUNCTION guard_production_wip_period_provenance()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  invalid_cost_links integer;
  invalid_wip_events integer;
  event_count integer;
  event_total numeric(28,8);
BEGIN
  IF TG_OP <> 'UPDATE'
     OR OLD.batch_status <> 'DRAFT'
     OR NEW.batch_status <> 'APPLIED' THEN
    RETURN NEW;
  END IF;

  -- Each actual-cost journal must remain in the same fiscal period as the
  -- immutable source cost transaction it posts.
  SELECT count(*) INTO invalid_cost_links
    FROM production_order_actual_costs a
    JOIN cost_transactions ct
      ON ct.tenant_id=a.tenant_id AND ct.company_id=a.company_id
     AND ct.id=a.cost_transaction_id
    JOIN journal_entries j
      ON j.tenant_id=a.tenant_id AND j.company_id=a.company_id
     AND j.id=a.journal_entry_id
   WHERE a.tenant_id=NEW.tenant_id AND a.company_id=NEW.company_id
     AND a.production_order_id=NEW.production_order_id
     AND a.execution_run_id=NEW.execution_run_id
     AND (j.source_cost_transaction_id IS DISTINCT FROM ct.id
          OR j.fiscal_period_id IS DISTINCT FROM ct.fiscal_period_id);

  IF invalid_cost_links <> 0 THEN
    RAISE EXCEPTION 'Production actual-cost journal period or source provenance does not match its cost transaction';
  END IF;

  -- Each WIP event must be the unique source origin of its journal, and the
  -- two events must represent the exact batch value as accumulation/completion.
  SELECT count(*),
         count(*) FILTER (WHERE j.source_production_wip_event_id IS DISTINCT FROM e.id
                           OR j.entry_status <> 'POSTED'),
         coalesce(sum(e.amount),0)
    INTO event_count,invalid_wip_events,event_total
    FROM production_wip_events e
    JOIN journal_entries j
      ON j.tenant_id=e.tenant_id AND j.company_id=e.company_id
     AND j.id=e.journal_entry_id
   WHERE e.tenant_id=NEW.tenant_id AND e.company_id=NEW.company_id
     AND e.batch_id=NEW.id;

  IF event_count <> 2 OR invalid_wip_events <> 0
     OR event_total IS DISTINCT FROM NEW.total_cost
     OR NOT EXISTS (
       SELECT 1 FROM production_wip_events e
        WHERE e.tenant_id=NEW.tenant_id AND e.company_id=NEW.company_id
          AND e.batch_id=NEW.id AND e.event_type='ACCUMULATION'
          AND e.amount=NEW.total_cost
     )
     OR NOT EXISTS (
       SELECT 1 FROM production_wip_events e
        WHERE e.tenant_id=NEW.tenant_id AND e.company_id=NEW.company_id
          AND e.batch_id=NEW.id AND e.event_type='COMPLETION'
          AND e.amount=NEW.total_cost
     ) THEN
    RAISE EXCEPTION 'WIP accumulation and completion events must match the applied batch and posted source journals';
  END IF;

  RETURN NEW;
END $$;

CREATE TRIGGER trg_prod_wip_period_provenance
  BEFORE UPDATE OF batch_status ON production_wip_batches
  FOR EACH ROW EXECUTE FUNCTION guard_production_wip_period_provenance();

COMMIT;

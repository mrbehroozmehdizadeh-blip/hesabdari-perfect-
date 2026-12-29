-- Stage 8 Batch 39: reconcile WIP cost totals to posted material, labor and overhead source ledgers.
BEGIN;

CREATE OR REPLACE FUNCTION guard_production_wip_batch_transition()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  posted_count integer;
  material_line_count integer;
  labor_link_count integer;
  overhead_link_count integer;
  material_source_total numeric(28,8);
  labor_source_total numeric(28,8);
  overhead_source_total numeric(28,8);
BEGIN
  IF TG_OP='INSERT' THEN
    IF NEW.batch_status<>'DRAFT' OR NEW.applied_by IS NOT NULL OR NEW.applied_at IS NOT NULL THEN
      RAISE EXCEPTION 'WIP batch must start as DRAFT';
    END IF;
    RETURN NEW;
  END IF;

  IF TG_OP='DELETE' THEN
    RAISE EXCEPTION 'WIP batches cannot be deleted';
  END IF;

  IF (NEW.tenant_id,NEW.company_id,NEW.production_order_id,NEW.execution_run_id,NEW.finished_goods_receipt_id,
      NEW.inventory_document_id,NEW.warehouse_id,NEW.item_id,NEW.material_cost,NEW.labor_cost,NEW.overhead_cost,
      NEW.conversion_cost,NEW.total_cost,NEW.stock_quantity_snapshot,NEW.average_unit_cost_snapshot,
      NEW.idempotency_key,NEW.request_fingerprint,NEW.created_by,NEW.created_at)
  IS DISTINCT FROM
     (OLD.tenant_id,OLD.company_id,OLD.production_order_id,OLD.execution_run_id,OLD.finished_goods_receipt_id,
      OLD.inventory_document_id,OLD.warehouse_id,OLD.item_id,OLD.material_cost,OLD.labor_cost,OLD.overhead_cost,
      OLD.conversion_cost,OLD.total_cost,OLD.stock_quantity_snapshot,OLD.average_unit_cost_snapshot,
      OLD.idempotency_key,OLD.request_fingerprint,OLD.created_by,OLD.created_at) THEN
    RAISE EXCEPTION 'WIP batch source and cost snapshot are immutable';
  END IF;

  IF OLD.batch_status='DRAFT' AND NEW.batch_status='APPLIED'
     AND NEW.applied_by IS NOT NULL AND NEW.applied_at IS NOT NULL THEN

    -- Material cost must be supported by posted inventory ISSUE documents
    -- and their immutable production material-consumption lines.
    SELECT count(*),coalesce(sum(l.extended_cost),0)
      INTO material_line_count,material_source_total
      FROM production_material_consumption_batches b
      JOIN inventory_documents d
        ON d.tenant_id=b.tenant_id AND d.company_id=b.company_id
       AND d.id=b.inventory_document_id
      JOIN production_material_consumption_lines l
        ON l.tenant_id=b.tenant_id AND l.company_id=b.company_id
       AND l.batch_id=b.id
     WHERE b.tenant_id=NEW.tenant_id AND b.company_id=NEW.company_id
       AND b.production_order_id=NEW.production_order_id
       AND b.execution_run_id=NEW.execution_run_id
       AND d.document_status='POSTED' AND d.document_type='ISSUE';

    IF material_line_count=0 OR material_source_total IS DISTINCT FROM NEW.material_cost THEN
      RAISE EXCEPTION 'WIP material cost does not reconcile to posted production material consumption';
    END IF;

    -- Labor and overhead must be backed by posted cost journals whose source
    -- transaction is the same immutable cost transaction linked to production.
    SELECT
      count(*) FILTER (WHERE a.cost_class='LABOR'),
      count(*) FILTER (WHERE a.cost_class='OVERHEAD'),
      coalesce(sum(ct.amount) FILTER (WHERE a.cost_class='LABOR'),0),
      coalesce(sum(ct.amount) FILTER (WHERE a.cost_class='OVERHEAD'),0)
      INTO labor_link_count,overhead_link_count,labor_source_total,overhead_source_total
      FROM production_order_actual_costs a
      JOIN cost_transactions ct
        ON ct.tenant_id=a.tenant_id AND ct.company_id=a.company_id
       AND ct.id=a.cost_transaction_id
      JOIN journal_entries j
        ON j.tenant_id=a.tenant_id AND j.company_id=a.company_id
       AND j.id=a.journal_entry_id
       AND j.source_cost_transaction_id=ct.id
       AND j.entry_status='POSTED'
     WHERE a.tenant_id=NEW.tenant_id AND a.company_id=NEW.company_id
       AND a.production_order_id=NEW.production_order_id
       AND a.execution_run_id=NEW.execution_run_id;

    IF labor_source_total IS DISTINCT FROM NEW.labor_cost
       OR overhead_source_total IS DISTINCT FROM NEW.overhead_cost
       OR (NEW.labor_cost>0 AND labor_link_count=0)
       OR (NEW.overhead_cost>0 AND overhead_link_count=0) THEN
      RAISE EXCEPTION 'WIP labor or overhead cost does not reconcile to posted production cost journals';
    END IF;

    SELECT count(*) INTO posted_count
      FROM production_wip_events e
      JOIN journal_entries j
        ON j.tenant_id=e.tenant_id AND j.company_id=e.company_id
       AND j.id=e.journal_entry_id
     WHERE e.tenant_id=NEW.tenant_id AND e.company_id=NEW.company_id
       AND e.batch_id=NEW.id AND j.entry_status='POSTED';

    IF posted_count<>2 OR NOT EXISTS(
      SELECT 1 FROM inventory_stock_value_adjustments a
       WHERE a.tenant_id=NEW.tenant_id AND a.company_id=NEW.company_id
         AND a.production_wip_batch_id=NEW.id
         AND a.inventory_document_id=NEW.inventory_document_id
         AND a.warehouse_id=NEW.warehouse_id AND a.item_id=NEW.item_id
         AND a.quantity_on_hand=NEW.stock_quantity_snapshot
    ) THEN
      RAISE EXCEPTION 'Both WIP journals and a matching inventory valuation adjustment are required before applying';
    END IF;

    RETURN NEW;
  END IF;

  RAISE EXCEPTION 'Invalid WIP batch transition';
END $$;

COMMIT;

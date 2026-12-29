-- Stage 8 Batch 38: enforce reconciliation of immutable production variance snapshots to applied WIP and source production records.
BEGIN;

CREATE OR REPLACE FUNCTION guard_production_cost_variance_snapshot_reconciled()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  source_record record;
BEGIN
  IF TG_OP <> 'INSERT' THEN
    RAISE EXCEPTION 'Production cost variance snapshots are append-only';
  END IF;

  SELECT
    o.planned_material_cost,
    o.planned_quantity,
    w.execution_run_id AS wip_execution_run_id,
    w.batch_status,
    w.material_cost AS wip_material_cost,
    w.labor_cost AS wip_labor_cost,
    w.overhead_cost AS wip_overhead_cost,
    w.total_cost AS wip_total_cost,
    fr.good_quantity,
    fr.scrap_quantity
  INTO source_record
  FROM production_wip_batches w
  JOIN production_orders o
    ON o.tenant_id = w.tenant_id
   AND o.company_id = w.company_id
   AND o.id = w.production_order_id
  JOIN production_finished_goods_receipts fr
    ON fr.tenant_id = w.tenant_id
   AND fr.company_id = w.company_id
   AND fr.id = w.finished_goods_receipt_id
   AND fr.execution_run_id = w.execution_run_id
   AND fr.production_order_id = w.production_order_id
  WHERE w.tenant_id = NEW.tenant_id
    AND w.company_id = NEW.company_id
    AND w.id = NEW.wip_batch_id
    AND w.production_order_id = NEW.production_order_id;

  IF NOT FOUND THEN
    RAISE EXCEPTION 'Variance snapshot source WIP/order/receipt lineage is invalid';
  END IF;

  IF source_record.batch_status <> 'APPLIED' THEN
    RAISE EXCEPTION 'Variance snapshot requires an applied WIP batch';
  END IF;

  IF NEW.execution_run_id IS DISTINCT FROM source_record.wip_execution_run_id THEN
    RAISE EXCEPTION 'Variance snapshot execution run does not match its WIP batch';
  END IF;

  IF NEW.planned_material_cost IS DISTINCT FROM source_record.planned_material_cost
     OR NEW.planned_output_quantity IS DISTINCT FROM source_record.planned_quantity THEN
    RAISE EXCEPTION 'Variance snapshot planned values do not match the production order';
  END IF;

  IF NEW.actual_material_cost IS DISTINCT FROM source_record.wip_material_cost
     OR NEW.labor_cost IS DISTINCT FROM source_record.wip_labor_cost
     OR NEW.overhead_cost IS DISTINCT FROM source_record.wip_overhead_cost
     OR NEW.total_actual_manufacturing_cost IS DISTINCT FROM source_record.wip_total_cost THEN
    RAISE EXCEPTION 'Variance snapshot actual costs do not match the applied WIP valuation';
  END IF;

  IF NEW.good_output_quantity IS DISTINCT FROM source_record.good_quantity
     OR NEW.scrap_quantity IS DISTINCT FROM source_record.scrap_quantity THEN
    RAISE EXCEPTION 'Variance snapshot output quantities do not match the finished-goods receipt';
  END IF;

  IF NEW.material_cost_variance IS DISTINCT FROM
       (source_record.wip_material_cost - source_record.planned_material_cost)
     OR NEW.output_quantity_variance IS DISTINCT FROM
       (source_record.good_quantity - source_record.planned_quantity) THEN
    RAISE EXCEPTION 'Variance snapshot variance values do not reconcile to source records';
  END IF;

  IF NEW.yield_rate IS DISTINCT FROM
       round(source_record.good_quantity /
         nullif(source_record.good_quantity + source_record.scrap_quantity, 0), 8)
     OR NEW.actual_unit_cost IS DISTINCT FROM
       round(source_record.wip_total_cost / nullif(source_record.good_quantity, 0), 8) THEN
    RAISE EXCEPTION 'Variance snapshot yield or unit cost does not reconcile to source quantities and WIP value';
  END IF;

  RETURN NEW;
END $$;

DROP TRIGGER trg_prod_variance_snapshot_append_only ON production_cost_variance_snapshots;
CREATE TRIGGER trg_prod_variance_snapshot_append_only
  BEFORE INSERT OR UPDATE OR DELETE ON production_cost_variance_snapshots
  FOR EACH ROW EXECUTE FUNCTION guard_production_cost_variance_snapshot_reconciled();

COMMIT;

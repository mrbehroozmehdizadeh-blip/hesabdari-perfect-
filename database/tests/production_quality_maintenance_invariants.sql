-- Rollback-only production quality and equipment maintenance schema invariants.
BEGIN;
DO $$$
BEGIN
 IF NOT EXISTS(SELECT 1 FROM pg_policies WHERE tablename='production_quality_inspections' AND policyname='tenant_production_quality_inspections') THEN
  RAISE EXCEPTION 'Production quality inspections must be tenant isolated';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_policies WHERE tablename='equipment_maintenance_orders' AND policyname='tenant_equipment_maintenance_orders') THEN
  RAISE EXCEPTION 'Equipment maintenance orders must be tenant isolated';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_policies WHERE tablename='equipment_maintenance_events' AND policyname='tenant_equipment_maintenance_events') THEN
  RAISE EXCEPTION 'Equipment maintenance events must be tenant isolated';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_production_quality_inspection_guard' AND NOT tgisinternal) THEN
  RAISE EXCEPTION 'Quality inspection quantity and append-only guard is missing';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_equipment_maintenance_order_guard' AND NOT tgisinternal) THEN
  RAISE EXCEPTION 'Maintenance lifecycle guard is missing';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_equipment_maintenance_event' AND NOT tgisinternal) THEN
  RAISE EXCEPTION 'Maintenance event audit trigger is missing';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_equipment_maintenance_event_append_only' AND NOT tgisinternal) THEN
  RAISE EXCEPTION 'Maintenance events must be append-only';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='ck_prod_quality_result') THEN
  RAISE EXCEPTION 'Quality result must reconcile accepted and rejected quantities';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='ck_equipment_maintenance_lifecycle') THEN
  RAISE EXCEPTION 'Maintenance lifecycle metadata constraint is missing';
 END IF;
END $$;

DO $$
BEGIN
 IF NOT EXISTS(SELECT 1 FROM information_schema.columns WHERE table_name='equipment_maintenance_orders' AND column_name='cost_center_id') OR
    NOT EXISTS(SELECT 1 FROM information_schema.columns WHERE table_name='equipment_maintenance_orders' AND column_name='cost_element_id') THEN
  RAISE EXCEPTION 'Maintenance cost dimensions are missing';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='fk_equipment_maintenance_cost_center') OR
    NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='fk_equipment_maintenance_cost_element') THEN
  RAISE EXCEPTION 'Maintenance cost dimensions must be company-scoped foreign keys';
 END IF;
 IF position('Maintenance order requires a cost center and cost element' in pg_get_functiondef('guard_equipment_maintenance_order()'::regprocedure))=0 THEN
  RAISE EXCEPTION 'Maintenance order creation must require cost dimensions';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM information_schema.columns WHERE table_name='equipment_maintenance_orders' AND column_name='started_by') OR
    NOT EXISTS(SELECT 1 FROM information_schema.columns WHERE table_name='equipment_maintenance_orders' AND column_name='cancelled_by') THEN
  RAISE EXCEPTION 'Maintenance lifecycle actors must be persisted';
 END IF;
 IF position('event_actor' in pg_get_functiondef('append_equipment_maintenance_event()'::regprocedure))=0 THEN
  RAISE EXCEPTION 'Maintenance event must record the actual transition actor';
 END IF;
END $$;
ROLLBACK;

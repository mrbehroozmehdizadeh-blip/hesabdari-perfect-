-- Preserve the actual actor for each equipment maintenance lifecycle transition.
BEGIN;
ALTER TABLE equipment_maintenance_orders
 ADD COLUMN started_by uuid NULL,
 ADD COLUMN cancelled_by uuid NULL;
UPDATE equipment_maintenance_orders SET started_by=created_by
 WHERE order_status IN('IN_PROGRESS','COMPLETED') AND started_by IS NULL;
UPDATE equipment_maintenance_orders SET cancelled_by=created_by
 WHERE order_status='CANCELLED' AND cancelled_by IS NULL;
ALTER TABLE equipment_maintenance_orders DROP CONSTRAINT ck_equipment_maintenance_lifecycle;
ALTER TABLE equipment_maintenance_orders ADD CONSTRAINT ck_equipment_maintenance_lifecycle CHECK(
 (order_status='PLANNED' AND actual_start IS NULL AND actual_end IS NULL AND started_by IS NULL AND cancelled_by IS NULL AND completed_by IS NULL AND completed_at IS NULL) OR
 (order_status='IN_PROGRESS' AND actual_start IS NOT NULL AND actual_end IS NULL AND started_by IS NOT NULL AND cancelled_by IS NULL AND completed_by IS NULL AND completed_at IS NULL) OR
 (order_status='COMPLETED' AND actual_start IS NOT NULL AND actual_end IS NOT NULL AND actual_end>=actual_start AND started_by IS NOT NULL AND cancelled_by IS NULL AND completed_by IS NOT NULL AND completed_at IS NOT NULL) OR
 (order_status='CANCELLED' AND actual_start IS NULL AND actual_end IS NULL AND started_by IS NULL AND cancelled_by IS NOT NULL AND completed_by IS NULL AND completed_at IS NULL)
);

CREATE OR REPLACE FUNCTION guard_equipment_maintenance_order()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP='INSERT' THEN
  IF NEW.order_status<>'PLANNED' OR NEW.actual_start IS NOT NULL OR NEW.actual_end IS NOT NULL OR
     NEW.started_by IS NOT NULL OR NEW.cancelled_by IS NOT NULL OR NEW.completed_by IS NOT NULL OR NEW.completed_at IS NOT NULL
  THEN RAISE EXCEPTION 'Maintenance orders must start in PLANNED state'; END IF;
  IF NEW.cost_center_id IS NULL OR NEW.cost_element_id IS NULL THEN RAISE EXCEPTION 'Maintenance order requires a cost center and cost element'; END IF;
  IF NOT EXISTS(SELECT 1 FROM cost_centers WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id AND id=NEW.cost_center_id AND is_active)
     OR NOT EXISTS(SELECT 1 FROM cost_elements WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id AND id=NEW.cost_element_id AND is_active) THEN
   RAISE EXCEPTION 'Maintenance cost dimensions must be active in the same company';
  END IF;
  RETURN NEW;
 END IF;
 IF TG_OP='DELETE' THEN RAISE EXCEPTION 'Maintenance orders cannot be deleted'; END IF;
 IF (NEW.tenant_id,NEW.company_id,NEW.asset_id,NEW.order_number,NEW.maintenance_type,NEW.scheduled_start,NEW.scheduled_end,NEW.cost_center_id,NEW.cost_element_id,NEW.created_by,NEW.created_at)
  IS DISTINCT FROM (OLD.tenant_id,OLD.company_id,OLD.asset_id,OLD.order_number,OLD.maintenance_type,OLD.scheduled_start,OLD.scheduled_end,OLD.cost_center_id,OLD.cost_element_id,OLD.created_by,OLD.created_at)
 THEN RAISE EXCEPTION 'Maintenance order identity, schedule and cost dimensions are immutable after creation'; END IF;
 IF OLD.order_status='PLANNED' AND NEW.order_status='IN_PROGRESS' THEN
  IF NEW.actual_start IS NULL OR NEW.started_by IS NULL OR NEW.actual_end IS NOT NULL OR NEW.cancelled_by IS NOT NULL THEN
   RAISE EXCEPTION 'Maintenance start timestamp and actor are required';
  END IF;
 ELSIF OLD.order_status='PLANNED' AND NEW.order_status='CANCELLED' THEN
  IF NEW.actual_start IS NOT NULL OR NEW.actual_end IS NOT NULL OR NEW.cancelled_by IS NULL OR NEW.started_by IS NOT NULL THEN
   RAISE EXCEPTION 'Maintenance cancellation actor is required for an unstarted order';
  END IF;
 ELSIF OLD.order_status='IN_PROGRESS' AND NEW.order_status='COMPLETED' THEN
  IF NEW.actual_end IS NULL OR NEW.completed_by IS NULL OR NEW.completed_at IS NULL OR NEW.actual_end<NEW.actual_start OR
     NEW.started_by IS DISTINCT FROM OLD.started_by OR NEW.cancelled_by IS NOT NULL THEN
   RAISE EXCEPTION 'Maintenance completion metadata is required';
  END IF;
 ELSE RAISE EXCEPTION 'Invalid maintenance order transition'; END IF;
 RETURN NEW;
END $$;

CREATE OR REPLACE FUNCTION append_equipment_maintenance_event()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE kind varchar(12); event_actor uuid;
BEGIN
 IF TG_OP='UPDATE' AND OLD.order_status IS NOT DISTINCT FROM NEW.order_status THEN RETURN NEW; END IF;
 kind:=CASE WHEN TG_OP='INSERT' THEN 'CREATED'
  WHEN NEW.order_status='IN_PROGRESS' THEN 'STARTED'
  WHEN NEW.order_status='COMPLETED' THEN 'COMPLETED'
  ELSE 'CANCELLED' END;
 event_actor:=CASE WHEN TG_OP='INSERT' THEN NEW.created_by
  WHEN NEW.order_status='IN_PROGRESS' THEN NEW.started_by
  WHEN NEW.order_status='COMPLETED' THEN NEW.completed_by
  ELSE NEW.cancelled_by END;
 INSERT INTO equipment_maintenance_events(tenant_id,company_id,maintenance_order_id,event_type,actor_id,payload)
 VALUES(NEW.tenant_id,NEW.company_id,NEW.id,kind,event_actor,
  jsonb_build_object('status',NEW.order_status,'laborCost',NEW.labor_cost,'materialCost',NEW.material_cost,'externalCost',NEW.external_cost,'downtimeHours',NEW.downtime_hours,'costCenterId',NEW.cost_center_id,'costElementId',NEW.cost_element_id));
 RETURN NEW;
END $$;
COMMIT;

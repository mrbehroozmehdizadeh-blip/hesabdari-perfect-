-- Production quality inspections and equipment maintenance lifecycle.
BEGIN;

INSERT INTO authorization_permissions(permission_code,description) VALUES
 ('PRODUCTION_QUALITY_READ','مشاهده بازرسی و نتایج کنترل کیفیت تولید'),
 ('PRODUCTION_QUALITY_MANAGE','ثبت بازرسی و تعیین وضعیت کیفیت محصول'),
 ('EQUIPMENT_MAINTENANCE_READ','مشاهده برنامه و سوابق نگهداری تجهیزات'),
 ('EQUIPMENT_MAINTENANCE_MANAGE','ایجاد و اجرای دستورکار نگهداری تجهیزات')
ON CONFLICT(permission_code) DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code)
 SELECT 'FINANCE_ADMIN',permission_code FROM authorization_permissions
 WHERE permission_code IN('PRODUCTION_QUALITY_READ','PRODUCTION_QUALITY_MANAGE','EQUIPMENT_MAINTENANCE_READ','EQUIPMENT_MAINTENANCE_MANAGE')
ON CONFLICT DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code) VALUES
 ('FINANCE_VIEWER','PRODUCTION_QUALITY_READ'),
 ('FINANCE_ACCOUNTANT','PRODUCTION_QUALITY_READ'),
 ('FINANCE_ACCOUNTANT','PRODUCTION_QUALITY_MANAGE'),
 ('FINANCE_VIEWER','EQUIPMENT_MAINTENANCE_READ'),
 ('FINANCE_ACCOUNTANT','EQUIPMENT_MAINTENANCE_READ'),
 ('FINANCE_ACCOUNTANT','EQUIPMENT_MAINTENANCE_MANAGE')
ON CONFLICT DO NOTHING;

CREATE TABLE production_quality_inspections(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL,
 receipt_id uuid NOT NULL, inspection_number varchar(60) NOT NULL,
 inspection_type varchar(12) NOT NULL, inspected_at timestamptz NOT NULL DEFAULT now(),
 inspected_quantity numeric(28,8) NOT NULL,
 accepted_quantity numeric(28,8) NOT NULL,
 rejected_quantity numeric(28,8) NOT NULL,
 result_status varchar(10) NOT NULL,
 defect_code varchar(80) NOT NULL DEFAULT '',
 notes varchar(1000) NOT NULL DEFAULT '',
 inspected_by uuid NOT NULL, created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_prod_quality_receipt FOREIGN KEY(tenant_id,company_id,receipt_id)
  REFERENCES production_finished_goods_receipts(tenant_id,company_id,id),
 CONSTRAINT uq_prod_quality_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_prod_quality_number UNIQUE(tenant_id,company_id,inspection_number),
 CONSTRAINT ck_prod_quality_type CHECK(inspection_type IN('IN_PROCESS','FINAL')),
 CONSTRAINT ck_prod_quality_quantities CHECK(inspected_quantity>0 AND accepted_quantity>=0 AND rejected_quantity>=0 AND accepted_quantity+rejected_quantity=inspected_quantity),
 CONSTRAINT ck_prod_quality_status CHECK(result_status IN('PASS','FAIL','PARTIAL')),
 CONSTRAINT ck_prod_quality_result CHECK(
  (result_status='PASS' AND rejected_quantity=0 AND accepted_quantity=inspected_quantity) OR
  (result_status='FAIL' AND accepted_quantity=0 AND rejected_quantity=inspected_quantity) OR
  (result_status='PARTIAL' AND accepted_quantity>0 AND rejected_quantity>0)
 )
);
CREATE INDEX ix_prod_quality_receipt ON production_quality_inspections(tenant_id,company_id,receipt_id,inspected_at);
ALTER TABLE production_quality_inspections ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_production_quality_inspections ON production_quality_inspections
 USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid)
 WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);

CREATE OR REPLACE FUNCTION guard_production_quality_inspection()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE receipt_quantity numeric(28,8); already_inspected numeric(28,8);
BEGIN
 IF TG_OP<>'INSERT' THEN RAISE EXCEPTION 'Production quality inspections are append-only'; END IF;
 SELECT good_quantity INTO receipt_quantity FROM production_finished_goods_receipts
  WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id AND id=NEW.receipt_id FOR UPDATE;
 IF receipt_quantity IS NULL THEN RAISE EXCEPTION 'Finished goods receipt not found'; END IF;
 SELECT coalesce(sum(inspected_quantity),0) INTO already_inspected
  FROM production_quality_inspections
  WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id AND receipt_id=NEW.receipt_id;
 IF already_inspected+NEW.inspected_quantity>receipt_quantity THEN
  RAISE EXCEPTION 'Inspected quantity exceeds the finished goods receipt quantity';
 END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_production_quality_inspection_guard
 BEFORE INSERT OR UPDATE OR DELETE ON production_quality_inspections
 FOR EACH ROW EXECUTE FUNCTION guard_production_quality_inspection();

CREATE TABLE equipment_maintenance_orders(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL,
 asset_id uuid NOT NULL, order_number varchar(60) NOT NULL,
 maintenance_type varchar(12) NOT NULL,
 order_status varchar(12) NOT NULL DEFAULT 'PLANNED',
 scheduled_start date NOT NULL, scheduled_end date NOT NULL,
 actual_start timestamptz, actual_end timestamptz,
 downtime_hours numeric(18,4) NOT NULL DEFAULT 0,
 labor_cost numeric(28,8) NOT NULL DEFAULT 0,
 material_cost numeric(28,8) NOT NULL DEFAULT 0,
 external_cost numeric(28,8) NOT NULL DEFAULT 0,
 description varchar(1000) NOT NULL DEFAULT '',
 created_by uuid NOT NULL, created_at timestamptz NOT NULL DEFAULT now(),
 completed_by uuid, completed_at timestamptz,
 CONSTRAINT fk_equipment_maintenance_asset FOREIGN KEY(tenant_id,company_id,asset_id)
  REFERENCES fixed_assets(tenant_id,company_id,id),
 CONSTRAINT uq_equipment_maintenance_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_equipment_maintenance_number UNIQUE(tenant_id,company_id,order_number),
 CONSTRAINT ck_equipment_maintenance_type CHECK(maintenance_type IN('PREVENTIVE','CORRECTIVE')),
 CONSTRAINT ck_equipment_maintenance_status CHECK(order_status IN('PLANNED','IN_PROGRESS','COMPLETED','CANCELLED')),
 CONSTRAINT ck_equipment_maintenance_dates CHECK(scheduled_end>=scheduled_start),
 CONSTRAINT ck_equipment_maintenance_cost CHECK(downtime_hours>=0 AND labor_cost>=0 AND material_cost>=0 AND external_cost>=0),
 CONSTRAINT ck_equipment_maintenance_lifecycle CHECK(
  (order_status IN('PLANNED','CANCELLED') AND actual_start IS NULL AND actual_end IS NULL AND completed_by IS NULL AND completed_at IS NULL) OR
  (order_status='IN_PROGRESS' AND actual_start IS NOT NULL AND actual_end IS NULL AND completed_by IS NULL AND completed_at IS NULL) OR
  (order_status='COMPLETED' AND actual_start IS NOT NULL AND actual_end IS NOT NULL AND actual_end>=actual_start AND completed_by IS NOT NULL AND completed_at IS NOT NULL)
 )
);
CREATE INDEX ix_equipment_maintenance_asset_date ON equipment_maintenance_orders(tenant_id,company_id,asset_id,scheduled_start DESC);
ALTER TABLE equipment_maintenance_orders ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_equipment_maintenance_orders ON equipment_maintenance_orders
 USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid)
 WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);

CREATE TABLE equipment_maintenance_events(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL, maintenance_order_id uuid NOT NULL,
 event_type varchar(12) NOT NULL, actor_id uuid NOT NULL, event_at timestamptz NOT NULL DEFAULT now(),
 payload jsonb NOT NULL DEFAULT '{}'::jsonb,
 CONSTRAINT fk_equipment_maintenance_event_order FOREIGN KEY(tenant_id,company_id,maintenance_order_id)
  REFERENCES equipment_maintenance_orders(tenant_id,company_id,id),
 CONSTRAINT ck_equipment_maintenance_event_type CHECK(event_type IN('CREATED','STARTED','COMPLETED','CANCELLED'))
);
ALTER TABLE equipment_maintenance_events ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_equipment_maintenance_events ON equipment_maintenance_events
 USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid)
 WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);

CREATE OR REPLACE FUNCTION guard_equipment_maintenance_order()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP='INSERT' THEN
  IF NEW.order_status<>'PLANNED' OR NEW.actual_start IS NOT NULL OR NEW.actual_end IS NOT NULL
    OR NEW.completed_by IS NOT NULL OR NEW.completed_at IS NOT NULL
  THEN RAISE EXCEPTION 'Maintenance orders must start in PLANNED state'; END IF;
  RETURN NEW;
 END IF;
 IF TG_OP='DELETE' THEN RAISE EXCEPTION 'Maintenance orders cannot be deleted'; END IF;
 IF (NEW.tenant_id,NEW.company_id,NEW.asset_id,NEW.order_number,NEW.maintenance_type,NEW.scheduled_start,NEW.scheduled_end,NEW.created_by,NEW.created_at)
  IS DISTINCT FROM (OLD.tenant_id,OLD.company_id,OLD.asset_id,OLD.order_number,OLD.maintenance_type,OLD.scheduled_start,OLD.scheduled_end,OLD.created_by,OLD.created_at)
 THEN RAISE EXCEPTION 'Maintenance order identity and schedule are immutable after creation'; END IF;
 IF OLD.order_status='PLANNED' AND NEW.order_status IN('IN_PROGRESS','CANCELLED') THEN
  IF NEW.order_status='IN_PROGRESS' AND (NEW.actual_start IS NULL OR NEW.actual_end IS NOT NULL) THEN RAISE EXCEPTION 'Maintenance start timestamp is required'; END IF;
  IF NEW.order_status='CANCELLED' AND (NEW.actual_start IS NOT NULL OR NEW.actual_end IS NOT NULL) THEN RAISE EXCEPTION 'Unstarted maintenance cannot have actual timestamps'; END IF;
 ELSIF OLD.order_status='IN_PROGRESS' AND NEW.order_status='COMPLETED' THEN
  IF NEW.actual_end IS NULL OR NEW.completed_by IS NULL OR NEW.completed_at IS NULL OR NEW.actual_end<NEW.actual_start THEN
   RAISE EXCEPTION 'Maintenance completion metadata is required';
  END IF;
 ELSE RAISE EXCEPTION 'Invalid maintenance order transition'; END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_equipment_maintenance_order_guard
 BEFORE INSERT OR UPDATE OR DELETE ON equipment_maintenance_orders
 FOR EACH ROW EXECUTE FUNCTION guard_equipment_maintenance_order();

CREATE OR REPLACE FUNCTION append_equipment_maintenance_event()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE kind varchar(12);
BEGIN
 IF TG_OP='UPDATE' AND OLD.order_status IS NOT DISTINCT FROM NEW.order_status THEN RETURN NEW; END IF;
 kind:=CASE WHEN TG_OP='INSERT' THEN 'CREATED'
  WHEN NEW.order_status='IN_PROGRESS' THEN 'STARTED'
  WHEN NEW.order_status='COMPLETED' THEN 'COMPLETED'
  ELSE 'CANCELLED' END;
 INSERT INTO equipment_maintenance_events(tenant_id,company_id,maintenance_order_id,event_type,actor_id,payload)
 VALUES(NEW.tenant_id,NEW.company_id,NEW.id,kind,
  CASE WHEN TG_OP='INSERT' THEN NEW.created_by ELSE coalesce(NEW.completed_by,NEW.created_by) END,
  jsonb_build_object('status',NEW.order_status,'laborCost',NEW.labor_cost,'materialCost',NEW.material_cost,'externalCost',NEW.external_cost,'downtimeHours',NEW.downtime_hours));
 RETURN NEW;
END $$;
CREATE TRIGGER trg_equipment_maintenance_event
 AFTER INSERT OR UPDATE ON equipment_maintenance_orders
 FOR EACH ROW EXECUTE FUNCTION append_equipment_maintenance_event();

CREATE OR REPLACE FUNCTION guard_equipment_maintenance_event_append_only()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP<>'INSERT' THEN RAISE EXCEPTION 'Equipment maintenance events are append-only'; END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_equipment_maintenance_event_append_only
 BEFORE UPDATE OR DELETE ON equipment_maintenance_events
 FOR EACH ROW EXECUTE FUNCTION guard_equipment_maintenance_event_append_only();

ALTER TABLE production_quality_inspections FORCE ROW LEVEL SECURITY;
ALTER TABLE equipment_maintenance_orders FORCE ROW LEVEL SECURITY;
ALTER TABLE equipment_maintenance_events FORCE ROW LEVEL SECURITY;
GRANT SELECT,INSERT ON TABLE production_quality_inspections,equipment_maintenance_events TO samaneh_runtime;
GRANT SELECT,INSERT,UPDATE,DELETE ON TABLE equipment_maintenance_orders TO samaneh_runtime;

COMMIT;

-- Production planning, BOM control and inventory reservation foundation.
BEGIN;

INSERT INTO authorization_permissions(permission_code,description) VALUES
 ('PRODUCTION_READ','مشاهده فرمول ساخت، سفارش تولید و ظرفیت مواد'),
 ('PRODUCTION_MANAGE','مدیریت BOM، سفارش و رزرو مواد اولیه')
ON CONFLICT(permission_code) DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code)
 SELECT 'FINANCE_ADMIN',permission_code FROM authorization_permissions
 WHERE permission_code IN('PRODUCTION_READ','PRODUCTION_MANAGE') ON CONFLICT DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code) VALUES
 ('FINANCE_VIEWER','PRODUCTION_READ'),('FINANCE_ACCOUNTANT','PRODUCTION_READ'),
 ('FINANCE_ACCOUNTANT','PRODUCTION_MANAGE')
ON CONFLICT DO NOTHING;

CREATE TABLE production_boms(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,
 bom_code varchar(60) NOT NULL,version_code varchar(24) NOT NULL DEFAULT '1',
 finished_item_id uuid NOT NULL,output_quantity numeric(28,8) NOT NULL,
 bom_status varchar(10) NOT NULL DEFAULT 'DRAFT',description varchar(500) NOT NULL DEFAULT '',
 created_by uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_production_bom_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT fk_production_bom_finished_item FOREIGN KEY(tenant_id,company_id,finished_item_id) REFERENCES inventory_items(tenant_id,company_id,id),
 CONSTRAINT uq_production_bom_tenant_company_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_production_bom_version UNIQUE(tenant_id,company_id,bom_code,version_code),
 CONSTRAINT ck_production_bom_output CHECK(output_quantity>0),
 CONSTRAINT ck_production_bom_status CHECK(bom_status IN('DRAFT','ACTIVE','RETIRED'))
);
CREATE TABLE production_bom_lines(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,bom_id uuid NOT NULL,
 line_number integer NOT NULL,material_item_id uuid NOT NULL,quantity_per_output numeric(28,8) NOT NULL,
 scrap_rate numeric(12,8) NOT NULL DEFAULT 0,description varchar(300) NOT NULL DEFAULT '',
 CONSTRAINT fk_production_bom_line_header FOREIGN KEY(tenant_id,company_id,bom_id) REFERENCES production_boms(tenant_id,company_id,id),
 CONSTRAINT fk_production_bom_line_item FOREIGN KEY(tenant_id,company_id,material_item_id) REFERENCES inventory_items(tenant_id,company_id,id),
 CONSTRAINT uq_production_bom_line_number UNIQUE(tenant_id,company_id,bom_id,line_number),
 CONSTRAINT uq_production_bom_line_item UNIQUE(tenant_id,company_id,bom_id,material_item_id),
 CONSTRAINT ck_production_bom_line_values CHECK(quantity_per_output>0 AND scrap_rate>=0 AND scrap_rate<1),
 CONSTRAINT ck_production_bom_line_not_finished CHECK(material_item_id IS NOT NULL)
);
CREATE TABLE production_orders(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,
 order_number varchar(60) NOT NULL,bom_id uuid NOT NULL,warehouse_id uuid NOT NULL,
 finished_item_id uuid NOT NULL,planned_quantity numeric(28,8) NOT NULL,
 expected_start_date date NOT NULL,due_date date NOT NULL,fiscal_period_id uuid NOT NULL,
 cost_center_id uuid NOT NULL,cost_element_id uuid NOT NULL,
 planned_material_cost numeric(28,8) NOT NULL DEFAULT 0,
 order_status varchar(12) NOT NULL DEFAULT 'DRAFT',description varchar(500) NOT NULL DEFAULT '',
 created_by uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT now(),
 released_by uuid,released_at timestamptz,cancelled_by uuid,cancelled_at timestamptz,
 CONSTRAINT fk_production_order_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT fk_production_order_bom FOREIGN KEY(tenant_id,company_id,bom_id) REFERENCES production_boms(tenant_id,company_id,id),
 CONSTRAINT fk_production_order_warehouse FOREIGN KEY(tenant_id,company_id,warehouse_id) REFERENCES inventory_warehouses(tenant_id,company_id,id),
 CONSTRAINT fk_production_order_item FOREIGN KEY(tenant_id,company_id,finished_item_id) REFERENCES inventory_items(tenant_id,company_id,id),
 CONSTRAINT fk_production_order_period FOREIGN KEY(tenant_id,company_id,fiscal_period_id) REFERENCES fiscal_periods(tenant_id,company_id,id),
 CONSTRAINT fk_production_order_center FOREIGN KEY(tenant_id,company_id,cost_center_id) REFERENCES cost_centers(tenant_id,company_id,id),
 CONSTRAINT fk_production_order_element FOREIGN KEY(tenant_id,company_id,cost_element_id) REFERENCES cost_elements(tenant_id,company_id,id),
 CONSTRAINT uq_production_order_tenant_company_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_production_order_number UNIQUE(tenant_id,company_id,order_number),
 CONSTRAINT ck_production_order_values CHECK(planned_quantity>0 AND planned_material_cost>=0 AND due_date>=expected_start_date),
 CONSTRAINT ck_production_order_status CHECK(order_status IN('DRAFT','RELEASED','CANCELLED')),
 CONSTRAINT ck_production_order_lifecycle CHECK(
  (order_status='DRAFT' AND released_by IS NULL AND released_at IS NULL AND cancelled_by IS NULL AND cancelled_at IS NULL) OR
  (order_status='RELEASED' AND released_by IS NOT NULL AND released_at IS NOT NULL AND cancelled_by IS NULL AND cancelled_at IS NULL) OR
  (order_status='CANCELLED' AND cancelled_by IS NOT NULL AND cancelled_at IS NOT NULL)
 )
);
CREATE TABLE production_order_materials(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,
 production_order_id uuid NOT NULL,line_number integer NOT NULL,material_item_id uuid NOT NULL,
 quantity_per_output numeric(28,8) NOT NULL,scrap_rate numeric(12,8) NOT NULL,
 planned_quantity numeric(28,8) NOT NULL,average_unit_cost numeric(28,8) NOT NULL,
 estimated_cost numeric(28,8) NOT NULL,
 CONSTRAINT fk_production_order_material_order FOREIGN KEY(tenant_id,company_id,production_order_id) REFERENCES production_orders(tenant_id,company_id,id),
 CONSTRAINT fk_production_order_material_item FOREIGN KEY(tenant_id,company_id,material_item_id) REFERENCES inventory_items(tenant_id,company_id,id),
 CONSTRAINT uq_production_order_material_id UNIQUE(tenant_id,company_id,production_order_id,id),
 CONSTRAINT uq_production_order_material_line UNIQUE(tenant_id,company_id,production_order_id,line_number),
 CONSTRAINT uq_production_order_material_item UNIQUE(tenant_id,company_id,production_order_id,material_item_id),
 CONSTRAINT ck_production_order_material_values CHECK(quantity_per_output>0 AND scrap_rate>=0 AND scrap_rate<1 AND planned_quantity>0 AND average_unit_cost>=0 AND estimated_cost>=0)
);
CREATE TABLE production_reservations(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,
 production_order_id uuid NOT NULL,production_order_material_id uuid NOT NULL,
 warehouse_id uuid NOT NULL,item_id uuid NOT NULL,reserved_quantity numeric(28,8) NOT NULL,
 reservation_status varchar(10) NOT NULL DEFAULT 'ACTIVE',
 created_at timestamptz NOT NULL DEFAULT now(),released_at timestamptz,
 CONSTRAINT fk_production_reservation_order FOREIGN KEY(tenant_id,company_id,production_order_id) REFERENCES production_orders(tenant_id,company_id,id),
 CONSTRAINT fk_production_reservation_line FOREIGN KEY(tenant_id,company_id,production_order_id,production_order_material_id) REFERENCES production_order_materials(tenant_id,company_id,production_order_id,id),
 CONSTRAINT fk_production_reservation_warehouse FOREIGN KEY(tenant_id,company_id,warehouse_id) REFERENCES inventory_warehouses(tenant_id,company_id,id),
 CONSTRAINT fk_production_reservation_item FOREIGN KEY(tenant_id,company_id,item_id) REFERENCES inventory_items(tenant_id,company_id,id),
 CONSTRAINT uq_production_reservation_order_line UNIQUE(tenant_id,company_id,production_order_material_id),
 CONSTRAINT ck_production_reservation_values CHECK(reserved_quantity>0 AND reservation_status IN('ACTIVE','RELEASED')),
 CONSTRAINT ck_production_reservation_release CHECK((reservation_status='ACTIVE' AND released_at IS NULL) OR (reservation_status='RELEASED' AND released_at IS NOT NULL))
);
CREATE TABLE production_order_events(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,
 production_order_id uuid NOT NULL,event_type varchar(12) NOT NULL,event_date timestamptz NOT NULL DEFAULT now(),
 actor_id uuid NOT NULL,payload jsonb NOT NULL DEFAULT '{}'::jsonb,
 CONSTRAINT fk_production_order_event_order FOREIGN KEY(tenant_id,company_id,production_order_id) REFERENCES production_orders(tenant_id,company_id,id),
 CONSTRAINT ck_production_order_event_type CHECK(event_type IN('CREATED','RELEASED','CANCELLED'))
);

CREATE INDEX ix_production_boms_finished ON production_boms(tenant_id,company_id,finished_item_id,bom_status);
CREATE INDEX ix_production_orders_status_date ON production_orders(tenant_id,company_id,order_status,expected_start_date);
CREATE INDEX ix_production_reservations_stock ON production_reservations(tenant_id,company_id,warehouse_id,item_id,reservation_status);

DO $$
DECLARE t text;
BEGIN
 FOREACH t IN ARRAY ARRAY['production_boms','production_bom_lines','production_orders','production_order_materials','production_reservations','production_order_events'] LOOP
  EXECUTE format('ALTER TABLE %I ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('CREATE POLICY %I ON %I USING(tenant_id=nullif(current_setting(''app.tenant_id'',true),'''')::uuid) WITH CHECK(tenant_id=nullif(current_setting(''app.tenant_id'',true),'''')::uuid)','tenant_'||t,t);
 END LOOP;
END $$;

CREATE OR REPLACE FUNCTION guard_production_bom_lifecycle()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP='INSERT' THEN
  IF NEW.bom_status<>'DRAFT' THEN RAISE EXCEPTION 'New BOMs must start as drafts'; END IF;
  RETURN NEW;
 END IF;
 IF TG_OP='DELETE' THEN
  IF OLD.bom_status<>'DRAFT' THEN RAISE EXCEPTION 'Active or retired BOMs cannot be deleted'; END IF;
  RETURN OLD;
 END IF;
 IF OLD.bom_status<>'DRAFT' AND (NEW.tenant_id,NEW.company_id,NEW.bom_code,NEW.version_code,NEW.finished_item_id,NEW.output_quantity,NEW.description,NEW.created_by)
  IS DISTINCT FROM (OLD.tenant_id,OLD.company_id,OLD.bom_code,OLD.version_code,OLD.finished_item_id,OLD.output_quantity,OLD.description,OLD.created_by)
 THEN RAISE EXCEPTION 'Activated BOM definitions are immutable'; END IF;
 IF NEW.bom_status<>OLD.bom_status AND NOT((OLD.bom_status='DRAFT' AND NEW.bom_status='ACTIVE') OR (OLD.bom_status='ACTIVE' AND NEW.bom_status='RETIRED'))
 THEN RAISE EXCEPTION 'Invalid BOM lifecycle transition'; END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_production_bom_lifecycle BEFORE INSERT OR UPDATE OR DELETE ON production_boms FOR EACH ROW EXECUTE FUNCTION guard_production_bom_lifecycle();

CREATE OR REPLACE FUNCTION guard_production_bom_line_mutation()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE t uuid;c uuid;b uuid;s varchar(10);
BEGIN
 IF TG_OP='DELETE' THEN t:=OLD.tenant_id;c:=OLD.company_id;b:=OLD.bom_id;
 ELSE t:=NEW.tenant_id;c:=NEW.company_id;b:=NEW.bom_id; END IF;
 SELECT bom_status INTO s FROM production_boms WHERE tenant_id=t AND company_id=c AND id=b FOR UPDATE;
 IF s IS DISTINCT FROM 'DRAFT' THEN RAISE EXCEPTION 'BOM lines can only change while BOM is draft'; END IF;
 IF TG_OP='DELETE' THEN RETURN OLD; END IF;
 IF EXISTS(SELECT 1 FROM production_boms WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id AND id=NEW.bom_id AND finished_item_id=NEW.material_item_id)
 THEN RAISE EXCEPTION 'Finished item cannot be a material in its own BOM'; END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_production_bom_line_mutation BEFORE INSERT OR UPDATE OR DELETE ON production_bom_lines FOR EACH ROW EXECUTE FUNCTION guard_production_bom_line_mutation();

CREATE OR REPLACE FUNCTION guard_production_order_lifecycle()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP='INSERT' THEN
  IF NEW.order_status<>'DRAFT' OR NEW.released_by IS NOT NULL OR NEW.released_at IS NOT NULL OR NEW.cancelled_by IS NOT NULL OR NEW.cancelled_at IS NOT NULL THEN RAISE EXCEPTION 'New production orders must start as drafts'; END IF;
  RETURN NEW;
 END IF;
 IF TG_OP='DELETE' THEN
  IF OLD.order_status<>'DRAFT' THEN RAISE EXCEPTION 'Released production orders cannot be deleted'; END IF;
  RETURN OLD;
 END IF;
 IF OLD.order_status<>'DRAFT' AND (NEW.tenant_id,NEW.company_id,NEW.order_number,NEW.bom_id,NEW.warehouse_id,NEW.finished_item_id,NEW.planned_quantity,NEW.expected_start_date,NEW.due_date,NEW.fiscal_period_id,NEW.cost_center_id,NEW.cost_element_id,NEW.planned_material_cost,NEW.created_by)
  IS DISTINCT FROM (OLD.tenant_id,OLD.company_id,OLD.order_number,OLD.bom_id,OLD.warehouse_id,OLD.finished_item_id,OLD.planned_quantity,OLD.expected_start_date,OLD.due_date,OLD.fiscal_period_id,OLD.cost_center_id,OLD.cost_element_id,OLD.planned_material_cost,OLD.created_by)
 THEN RAISE EXCEPTION 'Released production order definition is immutable'; END IF;
 IF NEW.order_status<>OLD.order_status AND NOT((OLD.order_status='DRAFT' AND NEW.order_status IN('RELEASED','CANCELLED')) OR (OLD.order_status='RELEASED' AND NEW.order_status='CANCELLED'))
 THEN RAISE EXCEPTION 'Invalid production order lifecycle transition'; END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_production_order_lifecycle BEFORE INSERT OR UPDATE OR DELETE ON production_orders FOR EACH ROW EXECUTE FUNCTION guard_production_order_lifecycle();

CREATE OR REPLACE FUNCTION guard_production_order_material_mutation()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE t uuid;c uuid;o uuid;s varchar(12);
BEGIN
 IF TG_OP='DELETE' THEN t:=OLD.tenant_id;c:=OLD.company_id;o:=OLD.production_order_id;
 ELSE t:=NEW.tenant_id;c:=NEW.company_id;o:=NEW.production_order_id; END IF;
 SELECT order_status INTO s FROM production_orders WHERE tenant_id=t AND company_id=c AND id=o FOR UPDATE;
 IF s IS DISTINCT FROM 'DRAFT' THEN RAISE EXCEPTION 'Production order material plan is immutable after release'; END IF;
 IF TG_OP='DELETE' THEN RETURN OLD; END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_production_order_material_mutation BEFORE INSERT OR UPDATE OR DELETE ON production_order_materials FOR EACH ROW EXECUTE FUNCTION guard_production_order_material_mutation();

CREATE OR REPLACE FUNCTION guard_production_reservation_transition()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE s varchar(12); expected_warehouse uuid; expected_item uuid; expected_qty numeric(28,8);
BEGIN
 IF TG_OP='INSERT' THEN
  SELECT o.order_status,o.warehouse_id,m.material_item_id,m.planned_quantity
   INTO s,expected_warehouse,expected_item,expected_qty
   FROM production_orders o JOIN production_order_materials m
    ON m.tenant_id=o.tenant_id AND m.company_id=o.company_id AND m.production_order_id=o.id
   WHERE o.tenant_id=NEW.tenant_id AND o.company_id=NEW.company_id
    AND o.id=NEW.production_order_id AND m.id=NEW.production_order_material_id FOR UPDATE OF o;
  IF s IS DISTINCT FROM 'RELEASED' OR NEW.reservation_status<>'ACTIVE'
    OR NEW.warehouse_id IS DISTINCT FROM expected_warehouse
    OR NEW.item_id IS DISTINCT FROM expected_item
    OR NEW.reserved_quantity IS DISTINCT FROM expected_qty
  THEN RAISE EXCEPTION 'Reservations must match a released production order material line'; END IF;
  RETURN NEW;
 END IF;
 IF TG_OP='DELETE' OR OLD.reservation_status<>'ACTIVE' OR NEW.reservation_status<>'RELEASED'
   OR (NEW.tenant_id,NEW.company_id,NEW.production_order_id,NEW.production_order_material_id,NEW.warehouse_id,NEW.item_id,NEW.reserved_quantity,NEW.created_at)
    IS DISTINCT FROM (OLD.tenant_id,OLD.company_id,OLD.production_order_id,OLD.production_order_material_id,OLD.warehouse_id,OLD.item_id,OLD.reserved_quantity,OLD.created_at)
 THEN RAISE EXCEPTION 'Production reservations are immutable except for release'; END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_production_reservation_transition BEFORE INSERT OR UPDATE OR DELETE ON production_reservations FOR EACH ROW EXECUTE FUNCTION guard_production_reservation_transition();

CREATE OR REPLACE FUNCTION guard_production_event_append_only()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN RAISE EXCEPTION 'Production order events are append-only'; END $$;
CREATE TRIGGER trg_production_event_append_only BEFORE UPDATE OR DELETE ON production_order_events FOR EACH ROW EXECUTE FUNCTION guard_production_event_append_only();

COMMIT;

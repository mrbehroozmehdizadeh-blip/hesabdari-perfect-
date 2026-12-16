BEGIN;
INSERT INTO authorization_permissions(permission_code,description) VALUES('PRODUCTION_MATERIAL_CONSUME','ثبت مصرف واقعی مواد اولیه در اجرای تولید') ON CONFLICT(permission_code) DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code) SELECT 'FINANCE_ADMIN',permission_code FROM authorization_permissions WHERE permission_code='PRODUCTION_MATERIAL_CONSUME' ON CONFLICT DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code) VALUES('FINANCE_ACCOUNTANT','PRODUCTION_MATERIAL_CONSUME') ON CONFLICT DO NOTHING;
ALTER TABLE production_reservations ADD COLUMN consumed_quantity numeric(28,8) NOT NULL DEFAULT 0;
ALTER TABLE production_reservations ADD CONSTRAINT ck_production_reservation_consumed CHECK(consumed_quantity>=0 AND consumed_quantity<=reserved_quantity);
CREATE OR REPLACE FUNCTION guard_production_reservation_transition() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE s varchar(12); expected_warehouse uuid; expected_item uuid; expected_qty numeric(28,8);
BEGIN
 IF TG_OP='INSERT' THEN
  SELECT o.order_status,o.warehouse_id,m.material_item_id,m.planned_quantity INTO s,expected_warehouse,expected_item,expected_qty
   FROM production_orders o JOIN production_order_materials m ON m.tenant_id=o.tenant_id AND m.company_id=o.company_id AND m.production_order_id=o.id
   WHERE o.tenant_id=NEW.tenant_id AND o.company_id=NEW.company_id AND o.id=NEW.production_order_id AND m.id=NEW.production_order_material_id FOR UPDATE OF o;
  IF s IS DISTINCT FROM 'RELEASED' OR NEW.reservation_status<>'ACTIVE' OR NEW.warehouse_id IS DISTINCT FROM expected_warehouse OR NEW.item_id IS DISTINCT FROM expected_item OR NEW.reserved_quantity IS DISTINCT FROM expected_qty OR NEW.consumed_quantity<>0 THEN RAISE EXCEPTION 'Reservations must match a released production order material line'; END IF;
  RETURN NEW;
 END IF;
 IF TG_OP='DELETE' THEN RAISE EXCEPTION 'Production reservations cannot be deleted'; END IF;
 IF (NEW.tenant_id,NEW.company_id,NEW.production_order_id,NEW.production_order_material_id,NEW.warehouse_id,NEW.item_id,NEW.reserved_quantity,NEW.created_at) IS DISTINCT FROM (OLD.tenant_id,OLD.company_id,OLD.production_order_id,OLD.production_order_material_id,OLD.warehouse_id,OLD.item_id,OLD.reserved_quantity,OLD.created_at) THEN RAISE EXCEPTION 'Production reservation identity is immutable'; END IF;
 IF OLD.reservation_status='ACTIVE' AND NEW.reservation_status='ACTIVE' AND NEW.consumed_quantity>OLD.consumed_quantity AND NEW.consumed_quantity<=OLD.reserved_quantity AND NEW.released_at IS NULL THEN RETURN NEW; END IF;
 IF OLD.reservation_status='ACTIVE' AND NEW.reservation_status='RELEASED' AND NEW.consumed_quantity=OLD.consumed_quantity AND NEW.released_at IS NOT NULL THEN RETURN NEW; END IF;
 RAISE EXCEPTION 'Invalid production reservation transition';
END $$;
CREATE TABLE production_material_consumption_batches(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,execution_run_id uuid NOT NULL,production_order_id uuid NOT NULL,inventory_document_id uuid NOT NULL,idempotency_key uuid NOT NULL,request_fingerprint char(64) NOT NULL,consumed_by uuid NOT NULL,consumed_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_prod_material_batch_run FOREIGN KEY(tenant_id,company_id,execution_run_id) REFERENCES production_execution_runs(tenant_id,company_id,id),
 CONSTRAINT fk_prod_material_batch_order FOREIGN KEY(tenant_id,company_id,production_order_id) REFERENCES production_orders(tenant_id,company_id,id),
 CONSTRAINT fk_prod_material_batch_document FOREIGN KEY(tenant_id,company_id,inventory_document_id) REFERENCES inventory_documents(tenant_id,company_id,id),
 CONSTRAINT uq_prod_material_batch_id UNIQUE(tenant_id,company_id,id),CONSTRAINT uq_prod_material_batch_idempotency UNIQUE(tenant_id,company_id,idempotency_key),CONSTRAINT uq_prod_material_batch_document UNIQUE(tenant_id,company_id,inventory_document_id),CONSTRAINT ck_prod_material_batch_fingerprint CHECK(request_fingerprint ~ '^[0-9a-f]{64}$')
);
CREATE TABLE production_material_consumption_lines(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,batch_id uuid NOT NULL,production_order_id uuid NOT NULL,production_order_material_id uuid NOT NULL,inventory_document_id uuid NOT NULL,inventory_document_line_id uuid NOT NULL,quantity numeric(28,8) NOT NULL,unit_cost numeric(28,8) NOT NULL,extended_cost numeric(28,8) NOT NULL,
 CONSTRAINT fk_prod_material_line_batch FOREIGN KEY(tenant_id,company_id,batch_id) REFERENCES production_material_consumption_batches(tenant_id,company_id,id),
 CONSTRAINT fk_prod_material_line_order_material FOREIGN KEY(tenant_id,company_id,production_order_id,production_order_material_id) REFERENCES production_order_materials(tenant_id,company_id,production_order_id,id),
 CONSTRAINT fk_prod_material_line_document_line FOREIGN KEY(tenant_id,company_id,inventory_document_id,inventory_document_line_id) REFERENCES inventory_document_lines(tenant_id,company_id,document_id,id),
 CONSTRAINT uq_prod_material_consumption_line UNIQUE(tenant_id,company_id,batch_id,production_order_material_id),CONSTRAINT ck_prod_material_consumption_values CHECK(quantity>0 AND unit_cost>=0 AND extended_cost>=0)
);
CREATE INDEX ix_prod_material_batches_run ON production_material_consumption_batches(tenant_id,company_id,execution_run_id,consumed_at);
CREATE INDEX ix_prod_material_lines_order_material ON production_material_consumption_lines(tenant_id,company_id,production_order_id,production_order_material_id);
ALTER TABLE production_material_consumption_batches ENABLE ROW LEVEL SECURITY;
ALTER TABLE production_material_consumption_lines ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_prod_material_batches ON production_material_consumption_batches USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
CREATE POLICY tenant_prod_material_lines ON production_material_consumption_lines USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
CREATE OR REPLACE FUNCTION guard_production_material_consumption_append_only() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN IF TG_OP<>'INSERT' THEN RAISE EXCEPTION 'Production material consumption records are append-only'; END IF; RETURN NEW; END $$;
CREATE TRIGGER trg_prod_material_batch_append_only BEFORE UPDATE OR DELETE ON production_material_consumption_batches FOR EACH ROW EXECUTE FUNCTION guard_production_material_consumption_append_only();
CREATE TRIGGER trg_prod_material_line_append_only BEFORE UPDATE OR DELETE ON production_material_consumption_lines FOR EACH ROW EXECUTE FUNCTION guard_production_material_consumption_append_only();
COMMIT;
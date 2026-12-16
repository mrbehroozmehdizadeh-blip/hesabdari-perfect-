BEGIN;
INSERT INTO authorization_permissions(permission_code,description) VALUES('PRODUCTION_FINISH','ثبت تکمیل تولید و ورود محصول نهایی به انبار') ON CONFLICT(permission_code) DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code) SELECT 'FINANCE_ADMIN',permission_code FROM authorization_permissions WHERE permission_code='PRODUCTION_FINISH' ON CONFLICT DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code) VALUES('FINANCE_ACCOUNTANT','PRODUCTION_FINISH') ON CONFLICT DO NOTHING;

ALTER TABLE production_execution_runs ADD COLUMN completed_by uuid;
ALTER TABLE production_execution_runs ADD COLUMN completed_at timestamptz;
ALTER TABLE production_execution_runs ADD COLUMN good_quantity numeric(28,8);
ALTER TABLE production_execution_runs ADD COLUMN scrap_quantity numeric(28,8);
ALTER TABLE production_execution_runs DROP CONSTRAINT ck_production_execution_status;
ALTER TABLE production_execution_runs ADD CONSTRAINT ck_production_execution_status CHECK(execution_status IN('RUNNING','PAUSED','COMPLETED'));
ALTER TABLE production_execution_runs DROP CONSTRAINT ck_production_execution_pause;
ALTER TABLE production_execution_runs ADD CONSTRAINT ck_production_execution_pause CHECK(
 (execution_status='RUNNING' AND paused_by IS NULL AND paused_at IS NULL) OR
 (execution_status='PAUSED' AND paused_by IS NOT NULL AND paused_at IS NOT NULL) OR
 (execution_status='COMPLETED' AND paused_by IS NULL AND paused_at IS NULL)
);
ALTER TABLE production_execution_runs ADD CONSTRAINT ck_production_execution_completion CHECK(
 (execution_status='COMPLETED' AND completed_by IS NOT NULL AND completed_at IS NOT NULL AND good_quantity>0 AND scrap_quantity>=0) OR
 (execution_status<>'COMPLETED' AND completed_by IS NULL AND completed_at IS NULL AND good_quantity IS NULL AND scrap_quantity IS NULL)
);

ALTER TABLE production_execution_events DROP CONSTRAINT ck_production_execution_event_type;
ALTER TABLE production_execution_events ADD CONSTRAINT ck_production_execution_event_type CHECK(event_type IN('STARTED','PAUSED','RESUMED','COMPLETED'));

CREATE TABLE production_finished_goods_receipts(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,
 execution_run_id uuid NOT NULL,production_order_id uuid NOT NULL,inventory_document_id uuid NOT NULL,
 finished_item_id uuid NOT NULL,warehouse_id uuid NOT NULL,good_quantity numeric(28,8) NOT NULL,
 scrap_quantity numeric(28,8) NOT NULL,material_cost numeric(28,8) NOT NULL,provisional_unit_cost numeric(28,8) NOT NULL,
 valuation_basis varchar(40) NOT NULL DEFAULT 'MATERIAL_ONLY_PROVISIONAL',
 idempotency_key uuid NOT NULL,request_fingerprint char(64) NOT NULL,
 received_by uuid NOT NULL,received_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_prod_finished_receipt_run FOREIGN KEY(tenant_id,company_id,execution_run_id) REFERENCES production_execution_runs(tenant_id,company_id,id),
 CONSTRAINT fk_prod_finished_receipt_order FOREIGN KEY(tenant_id,company_id,production_order_id) REFERENCES production_orders(tenant_id,company_id,id),
 CONSTRAINT fk_prod_finished_receipt_doc FOREIGN KEY(tenant_id,company_id,inventory_document_id) REFERENCES inventory_documents(tenant_id,company_id,id),
 CONSTRAINT fk_prod_finished_receipt_item FOREIGN KEY(tenant_id,company_id,finished_item_id) REFERENCES inventory_items(tenant_id,company_id,id),
 CONSTRAINT fk_prod_finished_receipt_warehouse FOREIGN KEY(tenant_id,company_id,warehouse_id) REFERENCES inventory_warehouses(tenant_id,company_id,id),
 CONSTRAINT uq_prod_finished_receipt_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_prod_finished_receipt_run UNIQUE(tenant_id,company_id,execution_run_id),
 CONSTRAINT uq_prod_finished_receipt_doc UNIQUE(tenant_id,company_id,inventory_document_id),
 CONSTRAINT uq_prod_finished_receipt_idempotency UNIQUE(tenant_id,company_id,idempotency_key),
 CONSTRAINT ck_prod_finished_receipt_values CHECK(good_quantity>0 AND scrap_quantity>=0 AND material_cost>=0 AND provisional_unit_cost>=0),
 CONSTRAINT ck_prod_finished_receipt_basis CHECK(valuation_basis='MATERIAL_ONLY_PROVISIONAL'),
 CONSTRAINT ck_prod_finished_receipt_fingerprint CHECK(request_fingerprint ~ '^[0-9a-f]{64}$')
);
CREATE INDEX ix_prod_finished_receipts_order ON production_finished_goods_receipts(tenant_id,company_id,production_order_id,received_at);
ALTER TABLE production_finished_goods_receipts ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_prod_finished_receipts ON production_finished_goods_receipts
 USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid)
 WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);

CREATE OR REPLACE FUNCTION guard_production_finished_receipt_append_only()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP<>'INSERT' THEN RAISE EXCEPTION 'Finished goods receipts are append-only'; END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_prod_finished_receipt_append_only
 BEFORE UPDATE OR DELETE ON production_finished_goods_receipts
 FOR EACH ROW EXECUTE FUNCTION guard_production_finished_receipt_append_only();

CREATE OR REPLACE FUNCTION guard_production_execution_run()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP='INSERT' THEN
  IF NEW.execution_status<>'RUNNING' OR NEW.started_by IS NULL OR NEW.started_at IS NULL
    OR NEW.paused_by IS NOT NULL OR NEW.paused_at IS NOT NULL
    OR NEW.completed_by IS NOT NULL OR NEW.completed_at IS NOT NULL
    OR NEW.good_quantity IS NOT NULL OR NEW.scrap_quantity IS NOT NULL
  THEN RAISE EXCEPTION 'A production execution must start in RUNNING state'; END IF;
  IF NOT EXISTS(SELECT 1 FROM production_orders o WHERE o.tenant_id=NEW.tenant_id AND o.company_id=NEW.company_id AND o.id=NEW.production_order_id AND o.order_status='RELEASED')
  THEN RAISE EXCEPTION 'Only released production orders can start execution'; END IF;
  RETURN NEW;
 END IF;
 IF TG_OP='DELETE' THEN RAISE EXCEPTION 'Production execution runs cannot be deleted'; END IF;
 IF (NEW.tenant_id,NEW.company_id,NEW.production_order_id,NEW.execution_number,NEW.started_by,NEW.started_at,NEW.created_at)
  IS DISTINCT FROM (OLD.tenant_id,OLD.company_id,OLD.production_order_id,OLD.execution_number,OLD.started_by,OLD.started_at,OLD.created_at)
 THEN RAISE EXCEPTION 'Production execution identity is immutable'; END IF;
 IF OLD.execution_status='RUNNING' AND NEW.execution_status='PAUSED' THEN
  IF NEW.paused_by IS NULL OR NEW.paused_at IS NULL OR NEW.completed_by IS NOT NULL OR NEW.completed_at IS NOT NULL OR NEW.good_quantity IS NOT NULL OR NEW.scrap_quantity IS NOT NULL
  THEN RAISE EXCEPTION 'Pause metadata is required'; END IF;
 ELSIF OLD.execution_status='PAUSED' AND NEW.execution_status='RUNNING' THEN
  IF NEW.last_resumed_by IS NULL OR NEW.last_resumed_at IS NULL OR NEW.paused_by IS NOT NULL OR NEW.paused_at IS NOT NULL OR NEW.completed_by IS NOT NULL OR NEW.completed_at IS NOT NULL OR NEW.good_quantity IS NOT NULL OR NEW.scrap_quantity IS NOT NULL
  THEN RAISE EXCEPTION 'Resume metadata is required'; END IF;
 ELSIF OLD.execution_status='RUNNING' AND NEW.execution_status='COMPLETED' THEN
  IF NEW.completed_by IS NULL OR NEW.completed_at IS NULL OR NEW.good_quantity IS NULL OR NEW.good_quantity<=0 OR NEW.scrap_quantity IS NULL OR NEW.scrap_quantity<0 OR NEW.paused_by IS NOT NULL OR NEW.paused_at IS NOT NULL
  THEN RAISE EXCEPTION 'Completion metadata is required'; END IF;
  IF NOT EXISTS(SELECT 1 FROM production_finished_goods_receipts x JOIN inventory_documents d ON d.tenant_id=x.tenant_id AND d.company_id=x.company_id AND d.id=x.inventory_document_id WHERE x.tenant_id=NEW.tenant_id AND x.company_id=NEW.company_id AND x.execution_run_id=NEW.id AND x.good_quantity=NEW.good_quantity AND x.scrap_quantity=NEW.scrap_quantity AND d.document_status='POSTED')
  THEN RAISE EXCEPTION 'A posted finished-goods receipt is required before execution completion'; END IF;
 ELSE RAISE EXCEPTION 'Invalid production execution transition'; END IF;
 RETURN NEW;
END $$;

COMMIT;
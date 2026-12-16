BEGIN;
INSERT INTO authorization_permissions(permission_code,description) VALUES
 ('PRODUCTION_WIP_READ','مشاهده بهای تمام‌شده و گردش کالای در جریان ساخت'),
 ('PRODUCTION_WIP_MANAGE','تنظیم حساب‌های تولید و نهایی‌سازی حسابداری WIP')
ON CONFLICT(permission_code) DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code)
 SELECT 'FINANCE_ADMIN',permission_code FROM authorization_permissions WHERE permission_code IN('PRODUCTION_WIP_READ','PRODUCTION_WIP_MANAGE') ON CONFLICT DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code) VALUES
 ('FINANCE_ACCOUNTANT','PRODUCTION_WIP_READ'),('FINANCE_ACCOUNTANT','PRODUCTION_WIP_MANAGE')
ON CONFLICT DO NOTHING;

CREATE TABLE production_account_mappings(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,
 mapping_role varchar(40) NOT NULL,account_id uuid NOT NULL,created_by uuid NOT NULL,updated_by uuid NOT NULL,
 created_at timestamptz NOT NULL DEFAULT now(),updated_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_prod_account_mapping_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT fk_prod_account_mapping_account FOREIGN KEY(tenant_id,company_id,account_id) REFERENCES accounts(tenant_id,company_id,id),
 CONSTRAINT uq_prod_account_mapping_role UNIQUE(tenant_id,company_id,mapping_role),
 CONSTRAINT uq_prod_account_mapping_account UNIQUE(tenant_id,company_id,account_id),
 CONSTRAINT ck_prod_account_mapping_role CHECK(mapping_role IN('PRODUCTION_WIP_ASSET','PRODUCTION_FINISHED_GOODS_ASSET'))
);
ALTER TABLE production_account_mappings ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_prod_account_mappings ON production_account_mappings
 USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid)
 WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);

CREATE TABLE production_wip_batches(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,
 production_order_id uuid NOT NULL,execution_run_id uuid NOT NULL,finished_goods_receipt_id uuid NOT NULL,
 inventory_document_id uuid NOT NULL,warehouse_id uuid NOT NULL,item_id uuid NOT NULL,
 material_cost numeric(28,8) NOT NULL,labor_cost numeric(28,8) NOT NULL,overhead_cost numeric(28,8) NOT NULL,
 conversion_cost numeric(28,8) NOT NULL,total_cost numeric(28,8) NOT NULL,
 stock_quantity_snapshot numeric(28,8) NOT NULL,average_unit_cost_snapshot numeric(28,8) NOT NULL,
 batch_status varchar(10) NOT NULL DEFAULT 'DRAFT',idempotency_key uuid NOT NULL,
 request_fingerprint char(64) NOT NULL,created_by uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT now(),
 applied_by uuid,applied_at timestamptz,
 CONSTRAINT fk_prod_wip_order FOREIGN KEY(tenant_id,company_id,production_order_id) REFERENCES production_orders(tenant_id,company_id,id),
 CONSTRAINT fk_prod_wip_run FOREIGN KEY(tenant_id,company_id,execution_run_id) REFERENCES production_execution_runs(tenant_id,company_id,id),
 CONSTRAINT fk_prod_wip_receipt FOREIGN KEY(tenant_id,company_id,finished_goods_receipt_id) REFERENCES production_finished_goods_receipts(tenant_id,company_id,id),
 CONSTRAINT fk_prod_wip_inventory_document FOREIGN KEY(tenant_id,company_id,inventory_document_id) REFERENCES inventory_documents(tenant_id,company_id,id),
 CONSTRAINT fk_prod_wip_warehouse FOREIGN KEY(tenant_id,company_id,warehouse_id) REFERENCES inventory_warehouses(tenant_id,company_id,id),
 CONSTRAINT fk_prod_wip_item FOREIGN KEY(tenant_id,company_id,item_id) REFERENCES inventory_items(tenant_id,company_id,id),
 CONSTRAINT uq_prod_wip_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_prod_wip_execution UNIQUE(tenant_id,company_id,execution_run_id),
 CONSTRAINT uq_prod_wip_idempotency UNIQUE(tenant_id,company_id,idempotency_key),
 CONSTRAINT ck_prod_wip_costs CHECK(material_cost>=0 AND labor_cost>=0 AND overhead_cost>=0 AND conversion_cost=labor_cost+overhead_cost AND total_cost=material_cost+conversion_cost),
 CONSTRAINT ck_prod_wip_snapshot CHECK(stock_quantity_snapshot>0 AND average_unit_cost_snapshot>=0),
 CONSTRAINT ck_prod_wip_status CHECK((batch_status='DRAFT' AND applied_by IS NULL AND applied_at IS NULL) OR (batch_status='APPLIED' AND applied_by IS NOT NULL AND applied_at IS NOT NULL)),
 CONSTRAINT ck_prod_wip_fingerprint CHECK(request_fingerprint ~ '^[0-9a-f]{64}$')
);
CREATE INDEX ix_prod_wip_order ON production_wip_batches(tenant_id,company_id,production_order_id,created_at);

CREATE TABLE production_wip_events(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,batch_id uuid NOT NULL,
 event_type varchar(16) NOT NULL,journal_entry_id uuid NOT NULL,amount numeric(28,8) NOT NULL,
 created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_prod_wip_event_batch FOREIGN KEY(tenant_id,company_id,batch_id) REFERENCES production_wip_batches(tenant_id,company_id,id),
 CONSTRAINT fk_prod_wip_event_journal FOREIGN KEY(tenant_id,company_id,journal_entry_id) REFERENCES journal_entries(tenant_id,company_id,id) DEFERRABLE INITIALLY DEFERRED,
 CONSTRAINT uq_prod_wip_event_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_prod_wip_event_journal UNIQUE(tenant_id,company_id,journal_entry_id),
 CONSTRAINT uq_prod_wip_event_type UNIQUE(tenant_id,company_id,batch_id,event_type),
 CONSTRAINT ck_prod_wip_event_type CHECK(event_type IN('ACCUMULATION','COMPLETION')),
 CONSTRAINT ck_prod_wip_event_amount CHECK(amount>0)
);
ALTER TABLE journal_entries ADD COLUMN source_production_wip_event_id uuid;
ALTER TABLE journal_entries ADD CONSTRAINT fk_journal_source_production_wip_event
 FOREIGN KEY(tenant_id,company_id,source_production_wip_event_id)
 REFERENCES production_wip_events(tenant_id,company_id,id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE journal_entries DROP CONSTRAINT ck_journal_single_source_origin;
ALTER TABLE journal_entries ADD CONSTRAINT ck_journal_single_source_origin CHECK(num_nonnulls(
 source_invoice_id,source_invoice_settlement_id,source_treasury_instrument_id,source_bank_statement_line_id,
 source_inventory_document_id,source_fixed_asset_event_id,source_cost_transaction_id,
 source_cost_allocation_batch_id,source_production_wip_event_id)<=1);
CREATE UNIQUE INDEX uq_journal_source_production_wip_event
 ON journal_entries(tenant_id,company_id,source_production_wip_event_id)
 WHERE source_production_wip_event_id IS NOT NULL;

CREATE OR REPLACE FUNCTION guard_journal_source_origin_immutable()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF (NEW.source_invoice_id,NEW.source_invoice_settlement_id,NEW.source_treasury_instrument_id,
     NEW.source_bank_statement_line_id,NEW.source_inventory_document_id,NEW.source_fixed_asset_event_id,
     NEW.source_cost_transaction_id,NEW.source_cost_allocation_batch_id,NEW.source_production_wip_event_id)
 IS DISTINCT FROM
    (OLD.source_invoice_id,OLD.source_invoice_settlement_id,OLD.source_treasury_instrument_id,
     OLD.source_bank_statement_line_id,OLD.source_inventory_document_id,OLD.source_fixed_asset_event_id,
     OLD.source_cost_transaction_id,OLD.source_cost_allocation_batch_id,OLD.source_production_wip_event_id)
 THEN RAISE EXCEPTION 'Journal source-document provenance is immutable'; END IF;
 RETURN NEW;
END $$;

ALTER TABLE production_wip_batches ENABLE ROW LEVEL SECURITY;
ALTER TABLE production_wip_events ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_prod_wip_batches ON production_wip_batches USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
CREATE POLICY tenant_prod_wip_events ON production_wip_events USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);

CREATE TABLE inventory_stock_value_adjustments(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,
 production_wip_batch_id uuid NOT NULL,inventory_document_id uuid NOT NULL,warehouse_id uuid NOT NULL,item_id uuid NOT NULL,
 quantity_on_hand numeric(28,8) NOT NULL,value_delta numeric(28,8) NOT NULL,
 previous_average_unit_cost numeric(28,8) NOT NULL,new_average_unit_cost numeric(28,8) NOT NULL,
 created_by uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_inventory_value_adjustment_wip FOREIGN KEY(tenant_id,company_id,production_wip_batch_id) REFERENCES production_wip_batches(tenant_id,company_id,id),
 CONSTRAINT fk_inventory_value_adjustment_doc FOREIGN KEY(tenant_id,company_id,inventory_document_id) REFERENCES inventory_documents(tenant_id,company_id,id),
 CONSTRAINT uq_inventory_value_adjustment_wip UNIQUE(tenant_id,company_id,production_wip_batch_id),
 CONSTRAINT ck_inventory_value_adjustment_values CHECK(quantity_on_hand>0 AND value_delta>=0 AND previous_average_unit_cost>=0 AND new_average_unit_cost>=previous_average_unit_cost)
);
ALTER TABLE inventory_stock_value_adjustments ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_inventory_value_adjustments ON inventory_stock_value_adjustments
 USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid)
 WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);

CREATE OR REPLACE FUNCTION guard_production_wip_batch_transition()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE posted_count integer;
BEGIN
 IF TG_OP='INSERT' THEN
  IF NEW.batch_status<>'DRAFT' OR NEW.applied_by IS NOT NULL OR NEW.applied_at IS NOT NULL THEN RAISE EXCEPTION 'WIP batch must start as DRAFT'; END IF;
  RETURN NEW;
 END IF;
 IF TG_OP='DELETE' THEN RAISE EXCEPTION 'WIP batches cannot be deleted'; END IF;
 IF (NEW.tenant_id,NEW.company_id,NEW.production_order_id,NEW.execution_run_id,NEW.finished_goods_receipt_id,
     NEW.inventory_document_id,NEW.warehouse_id,NEW.item_id,NEW.material_cost,NEW.labor_cost,NEW.overhead_cost,
     NEW.conversion_cost,NEW.total_cost,NEW.stock_quantity_snapshot,NEW.average_unit_cost_snapshot,
     NEW.idempotency_key,NEW.request_fingerprint,NEW.created_by,NEW.created_at)
 IS DISTINCT FROM
    (OLD.tenant_id,OLD.company_id,OLD.production_order_id,OLD.execution_run_id,OLD.finished_goods_receipt_id,
     OLD.inventory_document_id,OLD.warehouse_id,OLD.item_id,OLD.material_cost,OLD.labor_cost,OLD.overhead_cost,
     OLD.conversion_cost,OLD.total_cost,OLD.stock_quantity_snapshot,OLD.average_unit_cost_snapshot,
     OLD.idempotency_key,OLD.request_fingerprint,OLD.created_by,OLD.created_at)
 THEN RAISE EXCEPTION 'WIP batch source and cost snapshot are immutable'; END IF;
 IF OLD.batch_status='DRAFT' AND NEW.batch_status='APPLIED' AND NEW.applied_by IS NOT NULL AND NEW.applied_at IS NOT NULL THEN
  SELECT count(*) INTO posted_count FROM production_wip_events e JOIN journal_entries j
   ON j.tenant_id=e.tenant_id AND j.company_id=e.company_id AND j.id=e.journal_entry_id
  WHERE e.tenant_id=NEW.tenant_id AND e.company_id=NEW.company_id AND e.batch_id=NEW.id AND j.entry_status='POSTED';
  IF posted_count<>2 OR NOT EXISTS(SELECT 1 FROM inventory_stock_value_adjustments a WHERE a.tenant_id=NEW.tenant_id AND a.company_id=NEW.company_id AND a.production_wip_batch_id=NEW.id)
  THEN RAISE EXCEPTION 'Both WIP journals must be posted and inventory valuation adjustment must exist before applying'; END IF;
  RETURN NEW;
 END IF;
 RAISE EXCEPTION 'Invalid WIP batch transition';
END $$;
CREATE TRIGGER trg_prod_wip_batch_guard BEFORE INSERT OR UPDATE OR DELETE ON production_wip_batches FOR EACH ROW EXECUTE FUNCTION guard_production_wip_batch_transition();

CREATE OR REPLACE FUNCTION guard_production_wip_event_append_only()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN IF TG_OP<>'INSERT' THEN RAISE EXCEPTION 'WIP events are append-only'; END IF; RETURN NEW; END $$;
CREATE TRIGGER trg_prod_wip_event_append_only BEFORE UPDATE OR DELETE ON production_wip_events FOR EACH ROW EXECUTE FUNCTION guard_production_wip_event_append_only();
CREATE OR REPLACE FUNCTION guard_inventory_value_adjustment_append_only()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN IF TG_OP<>'INSERT' THEN RAISE EXCEPTION 'Inventory value adjustments are append-only'; END IF; RETURN NEW; END $$;
CREATE TRIGGER trg_inventory_value_adjustment_append_only BEFORE UPDATE OR DELETE ON inventory_stock_value_adjustments FOR EACH ROW EXECUTE FUNCTION guard_inventory_value_adjustment_append_only();

COMMIT;
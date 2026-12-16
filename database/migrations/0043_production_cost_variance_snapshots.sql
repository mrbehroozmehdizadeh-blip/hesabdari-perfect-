BEGIN;
CREATE TABLE production_cost_variance_snapshots(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,
 production_order_id uuid NOT NULL,execution_run_id uuid NOT NULL,wip_batch_id uuid NOT NULL,
 planned_material_cost numeric(28,8) NOT NULL,actual_material_cost numeric(28,8) NOT NULL,
 material_cost_variance numeric(28,8) NOT NULL,labor_cost numeric(28,8) NOT NULL,
 overhead_cost numeric(28,8) NOT NULL,total_actual_manufacturing_cost numeric(28,8) NOT NULL,
 planned_output_quantity numeric(28,8) NOT NULL,good_output_quantity numeric(28,8) NOT NULL,
 scrap_quantity numeric(28,8) NOT NULL,yield_rate numeric(18,8) NOT NULL,
 output_quantity_variance numeric(28,8) NOT NULL,actual_unit_cost numeric(28,8) NOT NULL,
 snapshot_payload jsonb NOT NULL,idempotency_key uuid NOT NULL,request_fingerprint char(64) NOT NULL,
 created_by uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_prod_variance_order FOREIGN KEY(tenant_id,company_id,production_order_id) REFERENCES production_orders(tenant_id,company_id,id),
 CONSTRAINT fk_prod_variance_run FOREIGN KEY(tenant_id,company_id,execution_run_id) REFERENCES production_execution_runs(tenant_id,company_id,id),
 CONSTRAINT fk_prod_variance_wip FOREIGN KEY(tenant_id,company_id,wip_batch_id) REFERENCES production_wip_batches(tenant_id,company_id,id),
 CONSTRAINT uq_prod_variance_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_prod_variance_wip UNIQUE(tenant_id,company_id,wip_batch_id),
 CONSTRAINT uq_prod_variance_idempotency UNIQUE(tenant_id,company_id,idempotency_key),
 CONSTRAINT ck_prod_variance_values CHECK(planned_material_cost>=0 AND actual_material_cost>=0 AND labor_cost>=0 AND overhead_cost>=0 AND total_actual_manufacturing_cost=actual_material_cost+labor_cost+overhead_cost AND planned_output_quantity>0 AND good_output_quantity>0 AND scrap_quantity>=0 AND yield_rate>=0 AND yield_rate<=1 AND actual_unit_cost>=0),
 CONSTRAINT ck_prod_variance_fingerprint CHECK(request_fingerprint ~ '^[0-9a-f]{64}$')
);
CREATE INDEX ix_prod_variance_order ON production_cost_variance_snapshots(tenant_id,company_id,production_order_id,created_at);
ALTER TABLE production_cost_variance_snapshots ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_prod_variance_snapshots ON production_cost_variance_snapshots
 USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid)
 WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
CREATE OR REPLACE FUNCTION guard_production_cost_variance_snapshot_append_only()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP<>'INSERT' THEN RAISE EXCEPTION 'Production cost variance snapshots are append-only'; END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_prod_variance_snapshot_append_only
 BEFORE UPDATE OR DELETE ON production_cost_variance_snapshots
 FOR EACH ROW EXECUTE FUNCTION guard_production_cost_variance_snapshot_append_only();
COMMIT;
BEGIN;
CREATE TABLE production_order_actual_costs(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,
 production_order_id uuid NOT NULL,execution_run_id uuid NOT NULL,cost_transaction_id uuid NOT NULL,
 journal_entry_id uuid NOT NULL,cost_class varchar(12) NOT NULL,
 idempotency_key uuid NOT NULL,request_fingerprint char(64) NOT NULL,
 created_by uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_prod_actual_cost_order FOREIGN KEY(tenant_id,company_id,production_order_id) REFERENCES production_orders(tenant_id,company_id,id),
 CONSTRAINT fk_prod_actual_cost_run FOREIGN KEY(tenant_id,company_id,execution_run_id) REFERENCES production_execution_runs(tenant_id,company_id,id),
 CONSTRAINT fk_prod_actual_cost_transaction FOREIGN KEY(tenant_id,company_id,cost_transaction_id) REFERENCES cost_transactions(tenant_id,company_id,id),
 CONSTRAINT fk_prod_actual_cost_journal FOREIGN KEY(tenant_id,company_id,journal_entry_id) REFERENCES journal_entries(tenant_id,company_id,id),
 CONSTRAINT uq_prod_actual_cost_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_prod_actual_cost_transaction UNIQUE(tenant_id,company_id,cost_transaction_id),
 CONSTRAINT uq_prod_actual_cost_journal UNIQUE(tenant_id,company_id,journal_entry_id),
 CONSTRAINT uq_prod_actual_cost_idempotency UNIQUE(tenant_id,company_id,idempotency_key),
 CONSTRAINT ck_prod_actual_cost_class CHECK(cost_class IN('LABOR','OVERHEAD')),
 CONSTRAINT ck_prod_actual_cost_fingerprint CHECK(request_fingerprint ~ '^[0-9a-f]{64}$')
);
CREATE INDEX ix_prod_actual_cost_order ON production_order_actual_costs(tenant_id,company_id,production_order_id,cost_class,created_at);
ALTER TABLE production_order_actual_costs ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_prod_actual_costs ON production_order_actual_costs
 USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid)
 WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
CREATE OR REPLACE FUNCTION guard_production_order_actual_cost_append_only()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP<>'INSERT' THEN RAISE EXCEPTION 'Production actual cost links are append-only'; END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_prod_actual_cost_append_only
 BEFORE UPDATE OR DELETE ON production_order_actual_costs
 FOR EACH ROW EXECUTE FUNCTION guard_production_order_actual_cost_append_only();
COMMIT;
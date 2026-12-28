-- Stage 8 batch 2: tenant-scoped immutable report result storage.
BEGIN;
CREATE TABLE analytics_report_run_results(
 tenant_id uuid NOT NULL,
 company_id uuid NOT NULL,
 run_id uuid NOT NULL,
 result_json jsonb NOT NULL,
 created_at timestamptz NOT NULL DEFAULT now(),
 expires_at timestamptz,
 CONSTRAINT pk_analytics_report_run_results PRIMARY KEY(tenant_id,company_id,run_id),
 CONSTRAINT fk_analytics_result_run FOREIGN KEY(tenant_id,company_id,run_id)
  REFERENCES analytics_report_runs(tenant_id,company_id,id),
 CONSTRAINT ck_analytics_result_json CHECK(jsonb_typeof(result_json)='array'),
 CONSTRAINT ck_analytics_result_expiry CHECK(expires_at IS NULL OR expires_at>created_at)
);
ALTER TABLE analytics_report_run_results ENABLE ROW LEVEL SECURITY;
ALTER TABLE analytics_report_run_results FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_analytics_report_run_results ON analytics_report_run_results
 USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid)
 WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
GRANT SELECT,INSERT ON TABLE analytics_report_run_results TO samaneh_runtime;
COMMIT;

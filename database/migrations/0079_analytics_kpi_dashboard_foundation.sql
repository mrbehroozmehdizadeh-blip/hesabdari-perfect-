-- Stage 8 batch 5: governed KPI and dashboard definitions with immutable versions/snapshots.
BEGIN;
INSERT INTO authorization_permissions(permission_code,description) VALUES
 ('ANALYTICS_KPI_READ','مشاهده شاخص‌های کلیدی عملکرد'),
 ('ANALYTICS_KPI_MANAGE','تعریف شاخص و ثبت ارزیابی آن'),
 ('ANALYTICS_DASHBOARD_READ','مشاهده داشبوردهای مدیریتی'),
 ('ANALYTICS_DASHBOARD_MANAGE','تعریف و انتشار داشبوردهای مدیریتی')
ON CONFLICT(permission_code) DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code)
SELECT 'FINANCE_ADMIN',permission_code FROM authorization_permissions
WHERE permission_code IN('ANALYTICS_KPI_READ','ANALYTICS_KPI_MANAGE','ANALYTICS_DASHBOARD_READ','ANALYTICS_DASHBOARD_MANAGE')
ON CONFLICT DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code) VALUES
 ('FINANCE_VIEWER','ANALYTICS_KPI_READ'),('FINANCE_VIEWER','ANALYTICS_DASHBOARD_READ'),
 ('FINANCE_ACCOUNTANT','ANALYTICS_KPI_READ'),('FINANCE_ACCOUNTANT','ANALYTICS_DASHBOARD_READ')
ON CONFLICT DO NOTHING;

CREATE TABLE analytics_kpi_definitions(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL,company_id uuid NOT NULL,
 kpi_code varchar(60) NOT NULL,kpi_name varchar(200) NOT NULL,
 description varchar(1500) NOT NULL DEFAULT '',
 report_id uuid NOT NULL,report_version_id uuid NOT NULL,
 measure_code varchar(12) NOT NULL,
 unit_code varchar(24) NOT NULL DEFAULT 'CURRENCY',
 target_value numeric(28,8),
 status varchar(12) NOT NULL DEFAULT 'ACTIVE',
 owner_user_id uuid NOT NULL,created_by uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_analytics_kpi_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT fk_analytics_kpi_report_version FOREIGN KEY(tenant_id,company_id,report_id,report_version_id)
  REFERENCES analytics_report_versions(tenant_id,company_id,report_id,id),
 CONSTRAINT uq_analytics_kpi_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_analytics_kpi_code UNIQUE(tenant_id,company_id,kpi_code),
 CONSTRAINT ck_analytics_kpi_code CHECK(kpi_code ~ '^[A-Z][A-Z0-9_]{1,59}$'),
 CONSTRAINT ck_analytics_kpi_name CHECK(length(btrim(kpi_name)) BETWEEN 1 AND 200),
 CONSTRAINT ck_analytics_kpi_measure CHECK(measure_code IN('debit','credit','net')),
 CONSTRAINT ck_analytics_kpi_unit CHECK(unit_code IN('CURRENCY','COUNT','PERCENT','DAYS')),
 CONSTRAINT ck_analytics_kpi_status CHECK(status IN('ACTIVE','ARCHIVED'))
);
CREATE INDEX ix_analytics_kpi_catalog ON analytics_kpi_definitions(tenant_id,company_id,status,kpi_code);

CREATE TABLE analytics_kpi_snapshots(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL,company_id uuid NOT NULL,kpi_id uuid NOT NULL,report_run_id uuid NOT NULL,
 period_start date NOT NULL,period_end date NOT NULL,value numeric(28,8) NOT NULL,
 target_value numeric(28,8),recorded_at timestamptz NOT NULL DEFAULT now(),recorded_by uuid NOT NULL,
 CONSTRAINT fk_analytics_kpi_snapshot_kpi FOREIGN KEY(tenant_id,company_id,kpi_id)
  REFERENCES analytics_kpi_definitions(tenant_id,company_id,id),
 CONSTRAINT fk_analytics_kpi_snapshot_run FOREIGN KEY(tenant_id,company_id,report_run_id)
  REFERENCES analytics_report_runs(tenant_id,company_id,id),
 CONSTRAINT ck_analytics_kpi_period CHECK(period_end>=period_start),
 CONSTRAINT uq_analytics_kpi_snapshot UNIQUE(tenant_id,company_id,kpi_id,report_run_id)
);
CREATE INDEX ix_analytics_kpi_snapshot_period ON analytics_kpi_snapshots(tenant_id,company_id,kpi_id,period_end DESC);

CREATE TABLE analytics_dashboards(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL,company_id uuid NOT NULL,
 dashboard_code varchar(60) NOT NULL,dashboard_name varchar(200) NOT NULL,
 description varchar(1500) NOT NULL DEFAULT '',
 sensitivity varchar(16) NOT NULL DEFAULT 'INTERNAL',
 status varchar(12) NOT NULL DEFAULT 'DRAFT',
 current_version integer NOT NULL DEFAULT 0,
 owner_user_id uuid NOT NULL,created_by uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_analytics_dashboard_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT uq_analytics_dashboard_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_analytics_dashboard_code UNIQUE(tenant_id,company_id,dashboard_code),
 CONSTRAINT ck_analytics_dashboard_code CHECK(dashboard_code ~ '^[A-Z][A-Z0-9_]{1,59}$'),
 CONSTRAINT ck_analytics_dashboard_sensitivity CHECK(sensitivity IN('PUBLIC','INTERNAL','CONFIDENTIAL','RESTRICTED')),
 CONSTRAINT ck_analytics_dashboard_status CHECK(status IN('DRAFT','ACTIVE','ARCHIVED'))
);
CREATE TABLE analytics_dashboard_versions(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL,company_id uuid NOT NULL,dashboard_id uuid NOT NULL,
 version_number integer NOT NULL,layout_spec jsonb NOT NULL,widget_spec jsonb NOT NULL,
 status varchar(12) NOT NULL DEFAULT 'DRAFT',created_by uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT now(),
 published_by uuid,published_at timestamptz,
 CONSTRAINT fk_analytics_dashboard_version_dashboard FOREIGN KEY(tenant_id,company_id,dashboard_id)
  REFERENCES analytics_dashboards(tenant_id,company_id,id),
 CONSTRAINT uq_analytics_dashboard_version UNIQUE(tenant_id,company_id,dashboard_id,version_number),
 CONSTRAINT uq_analytics_dashboard_version_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT ck_analytics_dashboard_version_number CHECK(version_number>0),
 CONSTRAINT ck_analytics_dashboard_layout CHECK(jsonb_typeof(layout_spec)='object'),
 CONSTRAINT ck_analytics_dashboard_widgets CHECK(jsonb_typeof(widget_spec)='array' AND jsonb_array_length(widget_spec)<=24),
 CONSTRAINT ck_analytics_dashboard_version_status CHECK(status IN('DRAFT','PUBLISHED')),
 CONSTRAINT ck_analytics_dashboard_version_publication CHECK((status='DRAFT' AND published_by IS NULL AND published_at IS NULL) OR
  (status='PUBLISHED' AND published_by IS NOT NULL AND published_at IS NOT NULL))
);
CREATE OR REPLACE FUNCTION protect_published_analytics_dashboard_version()
RETURNS trigger LANGUAGE plpgsql AS $dashboard_version$
BEGIN
 IF OLD.status='PUBLISHED' THEN RAISE EXCEPTION 'Published dashboard versions are immutable'; END IF;
 IF TG_OP='DELETE' THEN RETURN OLD; END IF;
 IF NEW.tenant_id<>OLD.tenant_id OR NEW.company_id<>OLD.company_id OR NEW.dashboard_id<>OLD.dashboard_id
  OR NEW.version_number<>OLD.version_number OR NEW.created_by<>OLD.created_by OR NEW.created_at<>OLD.created_at THEN
  RAISE EXCEPTION 'Dashboard version identity is immutable';
 END IF;
 RETURN NEW;
END $dashboard_version$;
CREATE TRIGGER trg_protect_analytics_dashboard_version BEFORE UPDATE OR DELETE ON analytics_dashboard_versions
 FOR EACH ROW EXECUTE FUNCTION protect_published_analytics_dashboard_version();

DO $analytics_rls$
DECLARE t text;
BEGIN
 FOREACH t IN ARRAY ARRAY['analytics_kpi_definitions','analytics_kpi_snapshots','analytics_dashboards','analytics_dashboard_versions'] LOOP
  EXECUTE format('ALTER TABLE %I ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('ALTER TABLE %I FORCE ROW LEVEL SECURITY',t);
  EXECUTE format('CREATE POLICY %I ON %I USING(tenant_id=nullif(current_setting(''app.tenant_id'',true),'''')::uuid) WITH CHECK(tenant_id=nullif(current_setting(''app.tenant_id'',true),'''')::uuid)','tenant_isolation_'||t,t);
 END LOOP;
END $analytics_rls$;
GRANT SELECT,INSERT,UPDATE ON TABLE analytics_kpi_definitions,analytics_dashboards,analytics_dashboard_versions TO samaneh_runtime;
GRANT SELECT,INSERT ON TABLE analytics_kpi_snapshots TO samaneh_runtime;
COMMIT;

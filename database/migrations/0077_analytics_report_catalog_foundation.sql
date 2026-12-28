-- Stage 8 batch 1: governed analytics report catalog and immutable report versions.
BEGIN;
INSERT INTO authorization_permissions(permission_code,description) VALUES
 ('REPORT_CATALOG_READ','مشاهده کاتالوگ گزارش‌ها و نسخه‌های منتشرشده'),
 ('REPORT_CATALOG_MANAGE','تعریف و انتشار نسخه گزارش‌ها'),
 ('REPORT_RUN','درخواست و مشاهده اجرای گزارش‌های مجاز')
ON CONFLICT(permission_code) DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code)
SELECT 'FINANCE_ADMIN',permission_code FROM authorization_permissions
WHERE permission_code IN('REPORT_CATALOG_READ','REPORT_CATALOG_MANAGE','REPORT_RUN') ON CONFLICT DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code) VALUES
 ('FINANCE_VIEWER','REPORT_CATALOG_READ'),('FINANCE_VIEWER','REPORT_RUN'),
 ('FINANCE_ACCOUNTANT','REPORT_CATALOG_READ'),('FINANCE_ACCOUNTANT','REPORT_RUN'),
 ('FINANCE_ACCOUNTANT','REPORT_CATALOG_MANAGE')
ON CONFLICT DO NOTHING;

CREATE TABLE analytics_report_definitions(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL,
 report_code varchar(60) NOT NULL, report_name varchar(200) NOT NULL,
 description varchar(1500) NOT NULL DEFAULT '',
 category varchar(40) NOT NULL DEFAULT 'FINANCE',
 sensitivity varchar(16) NOT NULL DEFAULT 'INTERNAL',
 status varchar(12) NOT NULL DEFAULT 'DRAFT',
 current_version integer NOT NULL DEFAULT 0,
 owner_user_id uuid NOT NULL, created_by uuid NOT NULL,
 created_at timestamptz NOT NULL DEFAULT now(), updated_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_analytics_report_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT uq_analytics_report_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_analytics_report_code UNIQUE(tenant_id,company_id,report_code),
 CONSTRAINT ck_analytics_report_code CHECK(report_code ~ '^[A-Z][A-Z0-9_]{1,59}$'),
 CONSTRAINT ck_analytics_report_name CHECK(length(btrim(report_name)) BETWEEN 1 AND 200),
 CONSTRAINT ck_analytics_report_category CHECK(category IN('FINANCE','ACCOUNTING','TREASURY','SALES','PURCHASE','INVENTORY','PRODUCTION','HR','EXECUTIVE','OTHER')),
 CONSTRAINT ck_analytics_report_sensitivity CHECK(sensitivity IN('PUBLIC','INTERNAL','CONFIDENTIAL','RESTRICTED')),
 CONSTRAINT ck_analytics_report_status CHECK(status IN('DRAFT','ACTIVE','ARCHIVED')),
 CONSTRAINT ck_analytics_report_version CHECK(current_version>=0)
);
CREATE INDEX ix_analytics_report_catalog ON analytics_report_definitions(tenant_id,company_id,category,status,report_name);

CREATE TABLE analytics_report_versions(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL, report_id uuid NOT NULL,
 version_number integer NOT NULL,
 query_spec jsonb NOT NULL,
 parameter_schema jsonb NOT NULL DEFAULT '{}'::jsonb,
 output_schema jsonb NOT NULL DEFAULT '{}'::jsonb,
 status varchar(12) NOT NULL DEFAULT 'DRAFT',
 created_by uuid NOT NULL, created_at timestamptz NOT NULL DEFAULT now(),
 published_by uuid, published_at timestamptz,
 CONSTRAINT fk_analytics_report_version_report FOREIGN KEY(tenant_id,company_id,report_id) REFERENCES analytics_report_definitions(tenant_id,company_id,id),
 CONSTRAINT uq_analytics_report_version UNIQUE(tenant_id,company_id,report_id,version_number),
 CONSTRAINT uq_analytics_report_version_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_analytics_report_version_report UNIQUE(tenant_id,company_id,report_id,id),
 CONSTRAINT ck_analytics_report_version_number CHECK(version_number>0),
 CONSTRAINT ck_analytics_report_query_object CHECK(jsonb_typeof(query_spec)='object'),
 CONSTRAINT ck_analytics_report_parameter_object CHECK(jsonb_typeof(parameter_schema)='object'),
 CONSTRAINT ck_analytics_report_output_object CHECK(jsonb_typeof(output_schema)='object'),
 CONSTRAINT ck_analytics_report_version_status CHECK(status IN('DRAFT','PUBLISHED','RETIRED')),
 CONSTRAINT ck_analytics_report_version_publication CHECK((status='DRAFT' AND published_by IS NULL AND published_at IS NULL) OR
  (status IN('PUBLISHED','RETIRED') AND published_by IS NOT NULL AND published_at IS NOT NULL))
);
CREATE INDEX ix_analytics_report_versions ON analytics_report_versions(tenant_id,company_id,report_id,version_number DESC);

CREATE OR REPLACE FUNCTION protect_published_analytics_report_version()
RETURNS trigger LANGUAGE plpgsql AS $report_version$
BEGIN
 IF TG_OP='DELETE' THEN
  IF OLD.status<>'DRAFT' THEN RAISE EXCEPTION 'Published report versions are immutable'; END IF;
  RETURN OLD;
 END IF;
 IF OLD.status<>'DRAFT' THEN RAISE EXCEPTION 'Published report versions are immutable'; END IF;
 IF NEW.tenant_id<>OLD.tenant_id OR NEW.company_id<>OLD.company_id OR NEW.report_id<>OLD.report_id
   OR NEW.version_number<>OLD.version_number OR NEW.created_by<>OLD.created_by OR NEW.created_at<>OLD.created_at THEN
  RAISE EXCEPTION 'Report version identity is immutable';
 END IF;
 RETURN NEW;
END $report_version$;
CREATE TRIGGER trg_protect_analytics_report_version BEFORE UPDATE OR DELETE ON analytics_report_versions
 FOR EACH ROW EXECUTE FUNCTION protect_published_analytics_report_version();

CREATE TABLE analytics_report_runs(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL, report_id uuid NOT NULL,
 report_version_id uuid NOT NULL, requested_by uuid NOT NULL,
 status varchar(12) NOT NULL DEFAULT 'QUEUED',
 parameters jsonb NOT NULL DEFAULT '{}'::jsonb,
 requested_at timestamptz NOT NULL DEFAULT now(), started_at timestamptz, finished_at timestamptz,
 result_storage_key varchar(500), result_row_count bigint, error_code varchar(80),
 CONSTRAINT fk_analytics_run_version FOREIGN KEY(tenant_id,company_id,report_id,report_version_id) REFERENCES analytics_report_versions(tenant_id,company_id,report_id,id),
 CONSTRAINT fk_analytics_run_report FOREIGN KEY(tenant_id,company_id,report_id) REFERENCES analytics_report_definitions(tenant_id,company_id,id),
 CONSTRAINT uq_analytics_run_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT ck_analytics_run_status CHECK(status IN('QUEUED','RUNNING','SUCCEEDED','FAILED','CANCELLED')),
 CONSTRAINT ck_analytics_run_parameters CHECK(jsonb_typeof(parameters)='object'),
 CONSTRAINT ck_analytics_run_row_count CHECK(result_row_count IS NULL OR result_row_count>=0),
 CONSTRAINT ck_analytics_run_lifecycle CHECK(
  (status='QUEUED' AND started_at IS NULL AND finished_at IS NULL) OR
  (status='RUNNING' AND started_at IS NOT NULL AND finished_at IS NULL) OR
  (status IN('SUCCEEDED','FAILED','CANCELLED') AND started_at IS NOT NULL AND finished_at IS NOT NULL)),
 CONSTRAINT ck_analytics_run_result CHECK(status<>'SUCCEEDED' OR (result_storage_key IS NOT NULL AND result_row_count IS NOT NULL)),
 CONSTRAINT ck_analytics_run_error CHECK(status<>'FAILED' OR error_code IS NOT NULL)
);
CREATE INDEX ix_analytics_runs_queue ON analytics_report_runs(tenant_id,company_id,status,requested_at);
CREATE INDEX ix_analytics_runs_report ON analytics_report_runs(tenant_id,company_id,report_id,requested_at DESC);

CREATE OR REPLACE FUNCTION guard_analytics_report_run_transition()
RETURNS trigger LANGUAGE plpgsql AS $report_run$
BEGIN
 IF OLD.status IN('SUCCEEDED','FAILED','CANCELLED') THEN RAISE EXCEPTION 'Terminal report runs are immutable'; END IF;
 IF (NEW.tenant_id,NEW.company_id,NEW.report_id,NEW.report_version_id,NEW.requested_by,NEW.parameters,NEW.requested_at)
   IS DISTINCT FROM
    (OLD.tenant_id,OLD.company_id,OLD.report_id,OLD.report_version_id,OLD.requested_by,OLD.parameters,OLD.requested_at) THEN
  RAISE EXCEPTION 'Report run request fields are immutable';
 END IF;
 IF NEW.status<>OLD.status AND NOT (
  (OLD.status='QUEUED' AND NEW.status IN('RUNNING','CANCELLED')) OR
  (OLD.status='RUNNING' AND NEW.status IN('SUCCEEDED','FAILED','CANCELLED'))
 ) THEN RAISE EXCEPTION 'Invalid report run transition: % -> %',OLD.status,NEW.status; END IF;
 RETURN NEW;
END $report_run$;
CREATE TRIGGER trg_guard_analytics_report_run BEFORE UPDATE ON analytics_report_runs
 FOR EACH ROW EXECUTE FUNCTION guard_analytics_report_run_transition();

DO $analytics_rls$
DECLARE t text;
BEGIN
 FOREACH t IN ARRAY ARRAY['analytics_report_definitions','analytics_report_versions','analytics_report_runs'] LOOP
  EXECUTE format('ALTER TABLE %I ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('ALTER TABLE %I FORCE ROW LEVEL SECURITY',t);
  EXECUTE format('CREATE POLICY %I ON %I USING(tenant_id=nullif(current_setting(''app.tenant_id'',true),'''')::uuid) WITH CHECK(tenant_id=nullif(current_setting(''app.tenant_id'',true),'''')::uuid)','tenant_isolation_'||t,t);
 END LOOP;
END $analytics_rls$;
GRANT SELECT,INSERT,UPDATE ON TABLE analytics_report_definitions,analytics_report_versions,analytics_report_runs TO samaneh_runtime;
COMMIT;

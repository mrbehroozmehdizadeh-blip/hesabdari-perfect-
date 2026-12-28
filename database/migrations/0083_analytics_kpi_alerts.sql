-- Stage 8: rule-based KPI thresholds and auditable alert lifecycle.
BEGIN;
ALTER TABLE analytics_kpi_snapshots ADD CONSTRAINT uq_analytics_kpi_snapshot_id UNIQUE(tenant_id,company_id,id);
INSERT INTO authorization_permissions(permission_code,description) VALUES
 ('ANALYTICS_KPI_ALERT_READ','مشاهده هشدارهای شاخص‌های کلیدی'),
 ('ANALYTICS_KPI_ALERT_MANAGE','تعریف قاعده و رسیدگی به هشدارهای شاخص')
ON CONFLICT(permission_code) DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code)
SELECT 'FINANCE_ADMIN',permission_code FROM authorization_permissions
WHERE permission_code IN('ANALYTICS_KPI_ALERT_READ','ANALYTICS_KPI_ALERT_MANAGE')
ON CONFLICT DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code) VALUES
 ('FINANCE_VIEWER','ANALYTICS_KPI_ALERT_READ'),('FINANCE_ACCOUNTANT','ANALYTICS_KPI_ALERT_READ')
ON CONFLICT DO NOTHING;

CREATE TABLE analytics_kpi_alert_rules(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL,company_id uuid NOT NULL,kpi_id uuid NOT NULL,
 rule_code varchar(60) NOT NULL,rule_name varchar(200) NOT NULL,
 operator_code varchar(12) NOT NULL,threshold_value numeric(28,8) NOT NULL,
 severity varchar(12) NOT NULL DEFAULT 'WARNING',is_active boolean NOT NULL DEFAULT true,
 created_by uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_analytics_kpi_alert_rule_kpi FOREIGN KEY(tenant_id,company_id,kpi_id)
  REFERENCES analytics_kpi_definitions(tenant_id,company_id,id),
 CONSTRAINT uq_analytics_kpi_alert_rule_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_analytics_kpi_alert_rule_code UNIQUE(tenant_id,company_id,kpi_id,rule_code),
 CONSTRAINT ck_analytics_kpi_alert_operator CHECK(operator_code IN('ABOVE','BELOW')),
 CONSTRAINT ck_analytics_kpi_alert_severity CHECK(severity IN('INFO','WARNING','CRITICAL'))
);
CREATE INDEX ix_analytics_kpi_alert_rules ON analytics_kpi_alert_rules(tenant_id,company_id,kpi_id,is_active);

CREATE TABLE analytics_kpi_alert_events(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL,company_id uuid NOT NULL,rule_id uuid NOT NULL,kpi_id uuid NOT NULL,snapshot_id uuid NOT NULL,
 observed_value numeric(28,8) NOT NULL,threshold_value numeric(28,8) NOT NULL,severity varchar(12) NOT NULL,
 status varchar(16) NOT NULL DEFAULT 'OPEN',triggered_at timestamptz NOT NULL DEFAULT now(),
 acknowledged_by uuid,acknowledged_at timestamptz,closed_by uuid,closed_at timestamptz,
 CONSTRAINT fk_analytics_kpi_alert_event_rule FOREIGN KEY(tenant_id,company_id,rule_id)
  REFERENCES analytics_kpi_alert_rules(tenant_id,company_id,id),
 CONSTRAINT fk_analytics_kpi_alert_event_kpi FOREIGN KEY(tenant_id,company_id,kpi_id)
  REFERENCES analytics_kpi_definitions(tenant_id,company_id,id),
 CONSTRAINT fk_analytics_kpi_alert_event_snapshot FOREIGN KEY(tenant_id,company_id,snapshot_id)
  REFERENCES analytics_kpi_snapshots(tenant_id,company_id,id),
 CONSTRAINT uq_analytics_kpi_alert_event UNIQUE(tenant_id,company_id,rule_id,snapshot_id),
 CONSTRAINT ck_analytics_kpi_alert_event_severity CHECK(severity IN('INFO','WARNING','CRITICAL')),
 CONSTRAINT ck_analytics_kpi_alert_event_status CHECK(status IN('OPEN','ACKNOWLEDGED','CLOSED')),
 CONSTRAINT ck_analytics_kpi_alert_event_ack CHECK((status='OPEN' AND acknowledged_by IS NULL AND acknowledged_at IS NULL)
  OR (status IN('ACKNOWLEDGED','CLOSED') AND acknowledged_by IS NOT NULL AND acknowledged_at IS NOT NULL)),
 CONSTRAINT ck_analytics_kpi_alert_event_closed CHECK((status='CLOSED' AND closed_by IS NOT NULL AND closed_at IS NOT NULL)
  OR (status<>'CLOSED' AND closed_by IS NULL AND closed_at IS NULL))
);
ALTER TABLE analytics_kpi_alert_events ADD CONSTRAINT uq_analytics_kpi_alert_event_id UNIQUE(tenant_id,company_id,id);
CREATE INDEX ix_analytics_kpi_alert_events ON analytics_kpi_alert_events(tenant_id,company_id,status,triggered_at DESC);

CREATE TABLE analytics_kpi_alert_history(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL,company_id uuid NOT NULL,alert_event_id uuid NOT NULL,
 from_status varchar(16),to_status varchar(16) NOT NULL,note varchar(1000) NOT NULL DEFAULT '',
 changed_by uuid NOT NULL,changed_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_analytics_kpi_alert_history_event FOREIGN KEY(tenant_id,company_id,alert_event_id)
  REFERENCES analytics_kpi_alert_events(tenant_id,company_id,id)
);
DO $analytics_alert_rls$
DECLARE t text;
BEGIN
 FOREACH t IN ARRAY ARRAY['analytics_kpi_alert_rules','analytics_kpi_alert_events','analytics_kpi_alert_history'] LOOP
  EXECUTE format('ALTER TABLE %I ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('ALTER TABLE %I FORCE ROW LEVEL SECURITY',t);
  EXECUTE format('CREATE POLICY %I ON %I USING(tenant_id=nullif(current_setting(''app.tenant_id'',true),'''')::uuid) WITH CHECK(tenant_id=nullif(current_setting(''app.tenant_id'',true),'''')::uuid)','tenant_isolation_'||t,t);
 END LOOP;
END $analytics_alert_rls$;
GRANT SELECT,INSERT,UPDATE ON TABLE analytics_kpi_alert_rules,analytics_kpi_alert_events TO samaneh_runtime;
GRANT SELECT,INSERT ON TABLE analytics_kpi_alert_history TO samaneh_runtime;
CREATE OR REPLACE FUNCTION guard_analytics_kpi_alert_event()
RETURNS trigger LANGUAGE plpgsql AS $alert_guard$
BEGIN
 IF NEW.tenant_id<>OLD.tenant_id OR NEW.company_id<>OLD.company_id OR NEW.rule_id<>OLD.rule_id
  OR NEW.kpi_id<>OLD.kpi_id OR NEW.snapshot_id<>OLD.snapshot_id OR NEW.observed_value<>OLD.observed_value
  OR NEW.threshold_value<>OLD.threshold_value OR NEW.severity<>OLD.severity OR NEW.triggered_at<>OLD.triggered_at THEN
  RAISE EXCEPTION 'KPI alert event identity and evidence are immutable';
 END IF;
 IF NOT ((OLD.status='OPEN' AND NEW.status='ACKNOWLEDGED') OR
         (OLD.status='ACKNOWLEDGED' AND NEW.status='CLOSED')) THEN
  RAISE EXCEPTION 'Invalid KPI alert event transition';
 END IF;
 RETURN NEW;
END;
$alert_guard$;
CREATE TRIGGER trg_guard_analytics_kpi_alert_event BEFORE UPDATE ON analytics_kpi_alert_events
 FOR EACH ROW EXECUTE FUNCTION guard_analytics_kpi_alert_event();
CREATE OR REPLACE FUNCTION reject_immutable_kpi_alert_history()
RETURNS trigger LANGUAGE plpgsql AS $alert_history$
BEGIN
 RAISE EXCEPTION 'KPI alert history is immutable';
END;
$alert_history$;
CREATE TRIGGER trg_analytics_kpi_alert_history_immutable BEFORE UPDATE OR DELETE ON analytics_kpi_alert_history
 FOR EACH ROW EXECUTE FUNCTION reject_immutable_kpi_alert_history();
COMMIT;

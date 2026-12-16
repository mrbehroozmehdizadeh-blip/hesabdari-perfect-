-- Controlled production execution runs. Material issue, finished-goods receipt and costing
-- are deliberately separate follow-on stages; this migration only governs run lifecycle.
BEGIN;

INSERT INTO authorization_permissions(permission_code,description) VALUES
 ('PRODUCTION_EXECUTION_READ','مشاهده اجرای عملیات تولید'),
 ('PRODUCTION_EXECUTION_MANAGE','شروع، توقف موقت و ازسرگیری اجرای تولید')
ON CONFLICT(permission_code) DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code)
 SELECT 'FINANCE_ADMIN',permission_code FROM authorization_permissions
 WHERE permission_code IN('PRODUCTION_EXECUTION_READ','PRODUCTION_EXECUTION_MANAGE')
ON CONFLICT DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code) VALUES
 ('FINANCE_VIEWER','PRODUCTION_EXECUTION_READ'),
 ('FINANCE_ACCOUNTANT','PRODUCTION_EXECUTION_READ'),
 ('FINANCE_ACCOUNTANT','PRODUCTION_EXECUTION_MANAGE')
ON CONFLICT DO NOTHING;

CREATE TABLE production_execution_runs(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL, production_order_id uuid NOT NULL,
 execution_number varchar(80) NOT NULL,
 execution_status varchar(10) NOT NULL DEFAULT 'RUNNING',
 started_by uuid NOT NULL, started_at timestamptz NOT NULL DEFAULT now(),
 last_resumed_by uuid, last_resumed_at timestamptz,
 paused_by uuid, paused_at timestamptz,
 created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_production_execution_order FOREIGN KEY(tenant_id,company_id,production_order_id)
  REFERENCES production_orders(tenant_id,company_id,id),
 CONSTRAINT uq_production_execution_tenant_company_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_production_execution_order UNIQUE(tenant_id,company_id,production_order_id),
 CONSTRAINT uq_production_execution_number UNIQUE(tenant_id,company_id,execution_number),
 CONSTRAINT ck_production_execution_status CHECK(execution_status IN('RUNNING','PAUSED')),
 CONSTRAINT ck_production_execution_pause CHECK(
  (execution_status='RUNNING' AND paused_by IS NULL AND paused_at IS NULL) OR
  (execution_status='PAUSED' AND paused_by IS NOT NULL AND paused_at IS NOT NULL)
 ),
 CONSTRAINT ck_production_execution_resume CHECK(
  (last_resumed_by IS NULL AND last_resumed_at IS NULL) OR
  (last_resumed_by IS NOT NULL AND last_resumed_at IS NOT NULL)
 )
);
CREATE TABLE production_execution_events(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL, execution_run_id uuid NOT NULL,
 event_type varchar(10) NOT NULL, actor_id uuid NOT NULL,
 event_at timestamptz NOT NULL DEFAULT now(), payload jsonb NOT NULL DEFAULT '{}'::jsonb,
 CONSTRAINT fk_production_execution_event_run FOREIGN KEY(tenant_id,company_id,execution_run_id)
  REFERENCES production_execution_runs(tenant_id,company_id,id),
 CONSTRAINT ck_production_execution_event_type CHECK(event_type IN('STARTED','PAUSED','RESUMED'))
);
CREATE INDEX ix_production_execution_status ON production_execution_runs(tenant_id,company_id,execution_status,started_at DESC);
CREATE INDEX ix_production_execution_events_run ON production_execution_events(tenant_id,company_id,execution_run_id,event_at);

ALTER TABLE production_execution_runs ENABLE ROW LEVEL SECURITY;
ALTER TABLE production_execution_events ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_production_execution_runs ON production_execution_runs
 USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid)
 WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
CREATE POLICY tenant_production_execution_events ON production_execution_events
 USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid)
 WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);

CREATE OR REPLACE FUNCTION guard_production_execution_run()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP='INSERT' THEN
  IF NEW.execution_status<>'RUNNING' OR NEW.started_by IS NULL OR NEW.started_at IS NULL
    OR NEW.paused_by IS NOT NULL OR NEW.paused_at IS NOT NULL
  THEN RAISE EXCEPTION 'A production execution must start in RUNNING state'; END IF;
  IF NOT EXISTS(SELECT 1 FROM production_orders o WHERE o.tenant_id=NEW.tenant_id
    AND o.company_id=NEW.company_id AND o.id=NEW.production_order_id AND o.order_status='RELEASED')
  THEN RAISE EXCEPTION 'Only released production orders can start execution'; END IF;
  RETURN NEW;
 END IF;
 IF TG_OP='DELETE' THEN RAISE EXCEPTION 'Production execution runs cannot be deleted'; END IF;
 IF (NEW.tenant_id,NEW.company_id,NEW.production_order_id,NEW.execution_number,NEW.started_by,NEW.started_at,NEW.created_at)
  IS DISTINCT FROM (OLD.tenant_id,OLD.company_id,OLD.production_order_id,OLD.execution_number,OLD.started_by,OLD.started_at,OLD.created_at)
 THEN RAISE EXCEPTION 'Production execution identity is immutable'; END IF;
 IF OLD.execution_status='RUNNING' AND NEW.execution_status='PAUSED' THEN
  IF NEW.paused_by IS NULL OR NEW.paused_at IS NULL THEN RAISE EXCEPTION 'Pause metadata is required'; END IF;
 ELSIF OLD.execution_status='PAUSED' AND NEW.execution_status='RUNNING' THEN
  IF NEW.last_resumed_by IS NULL OR NEW.last_resumed_at IS NULL OR NEW.paused_by IS NOT NULL OR NEW.paused_at IS NOT NULL
  THEN RAISE EXCEPTION 'Resume metadata is required'; END IF;
 ELSE RAISE EXCEPTION 'Invalid production execution transition'; END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_production_execution_run_guard
 BEFORE INSERT OR UPDATE OR DELETE ON production_execution_runs
 FOR EACH ROW EXECUTE FUNCTION guard_production_execution_run();

CREATE OR REPLACE FUNCTION guard_production_execution_event_append_only()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP<>'INSERT' THEN RAISE EXCEPTION 'Production execution events are append-only'; END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_production_execution_event_append_only
 BEFORE INSERT OR UPDATE OR DELETE ON production_execution_events
 FOR EACH ROW EXECUTE FUNCTION guard_production_execution_event_append_only();

COMMIT;

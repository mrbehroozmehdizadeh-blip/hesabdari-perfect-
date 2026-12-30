-- Stage 8 batch 49: durable leases and safe recovery for queued analytics report runs.
BEGIN;

ALTER TABLE analytics_report_runs
  ADD COLUMN attempt_count integer NOT NULL DEFAULT 0,
  ADD COLUMN max_attempts integer NOT NULL DEFAULT 3,
  ADD COLUMN worker_id varchar(120),
  ADD COLUMN lease_expires_at timestamptz,
  ADD COLUMN heartbeat_at timestamptz,
  ADD COLUMN next_attempt_at timestamptz NOT NULL DEFAULT now(),
  ADD COLUMN last_error_code varchar(80);

ALTER TABLE analytics_report_runs
  ADD CONSTRAINT ck_analytics_run_attempts CHECK(attempt_count>=0 AND max_attempts BETWEEN 1 AND 10 AND attempt_count<=max_attempts),
  ADD CONSTRAINT ck_analytics_run_lease CHECK(
    (status='RUNNING' AND (
      (worker_id IS NULL AND lease_expires_at IS NULL AND heartbeat_at IS NULL)
      OR (worker_id IS NOT NULL AND lease_expires_at IS NOT NULL AND heartbeat_at IS NOT NULL)
    ))
    OR (status<>'RUNNING' AND worker_id IS NULL AND lease_expires_at IS NULL AND heartbeat_at IS NULL)
  );

CREATE INDEX ix_analytics_runs_claimable
  ON analytics_report_runs(tenant_id,company_id,next_attempt_at,requested_at)
  WHERE status='QUEUED';
CREATE INDEX ix_analytics_runs_expired_lease
  ON analytics_report_runs(tenant_id,company_id,lease_expires_at)
  WHERE status='RUNNING';

CREATE OR REPLACE FUNCTION guard_analytics_report_run_transition()
RETURNS trigger LANGUAGE plpgsql AS $report_run$
BEGIN
 IF OLD.status IN('SUCCEEDED','FAILED','CANCELLED') THEN
   RAISE EXCEPTION 'Terminal report runs are immutable';
 END IF;
 IF (NEW.tenant_id,NEW.company_id,NEW.report_id,NEW.report_version_id,NEW.requested_by,NEW.parameters,NEW.requested_at)
   IS DISTINCT FROM
    (OLD.tenant_id,OLD.company_id,OLD.report_id,OLD.report_version_id,OLD.requested_by,OLD.parameters,OLD.requested_at) THEN
  RAISE EXCEPTION 'Report run request fields are immutable';
 END IF;
 IF NEW.status<>OLD.status AND NOT (
  (OLD.status='QUEUED' AND NEW.status IN('RUNNING','CANCELLED')) OR
  (OLD.status='RUNNING' AND NEW.status IN('SUCCEEDED','FAILED','CANCELLED')) OR
  (OLD.status='RUNNING' AND NEW.status='QUEUED' AND OLD.lease_expires_at<=clock_timestamp()
    AND OLD.attempt_count<OLD.max_attempts)
 ) THEN
  RAISE EXCEPTION 'Invalid report run transition: % -> %',OLD.status,NEW.status;
 END IF;
 RETURN NEW;
END $report_run$;

CREATE OR REPLACE FUNCTION claim_next_analytics_report_run(
 p_tenant_id uuid,p_company_id uuid,p_worker_id varchar,p_lease_seconds integer DEFAULT 120
)
RETURNS TABLE(run_id uuid,report_id uuid,report_version_id uuid,requested_by uuid,parameters jsonb,attempt_count integer)
LANGUAGE plpgsql
SECURITY INVOKER
AS $claim$
BEGIN
 IF nullif(current_setting('app.tenant_id',true),'')::uuid IS DISTINCT FROM p_tenant_id THEN
  RAISE EXCEPTION 'Tenant context mismatch';
 END IF;
 IF p_worker_id IS NULL OR length(btrim(p_worker_id)) NOT BETWEEN 1 AND 120 THEN
  RAISE EXCEPTION 'Invalid worker identifier';
 END IF;
 IF p_lease_seconds NOT BETWEEN 30 AND 900 THEN
  RAISE EXCEPTION 'Lease duration must be between 30 and 900 seconds';
 END IF;
 RETURN QUERY
 WITH candidate AS (
  SELECT r.id
    FROM analytics_report_runs r
   WHERE r.tenant_id=p_tenant_id AND r.company_id=p_company_id
     AND r.status='QUEUED' AND r.next_attempt_at<=clock_timestamp()
     AND r.attempt_count<r.max_attempts
   ORDER BY r.next_attempt_at,r.requested_at,r.id
   FOR UPDATE SKIP LOCKED
   LIMIT 1
 )
 UPDATE analytics_report_runs r
    SET status='RUNNING',started_at=clock_timestamp(),finished_at=NULL,
        attempt_count=r.attempt_count+1,worker_id=p_worker_id,
        heartbeat_at=clock_timestamp(),
        lease_expires_at=clock_timestamp()+make_interval(secs=>p_lease_seconds),
        error_code=NULL,last_error_code=NULL
   FROM candidate c
  WHERE r.id=c.id AND r.tenant_id=p_tenant_id AND r.company_id=p_company_id
 RETURNING r.id,r.report_id,r.report_version_id,r.requested_by,r.parameters,r.attempt_count;
END $claim$;

CREATE OR REPLACE FUNCTION heartbeat_analytics_report_run(
 p_tenant_id uuid,p_company_id uuid,p_run_id uuid,p_worker_id varchar,p_lease_seconds integer DEFAULT 120
)
RETURNS boolean LANGUAGE plpgsql SECURITY INVOKER AS $heartbeat$
DECLARE changed integer;
BEGIN
 IF nullif(current_setting('app.tenant_id',true),'')::uuid IS DISTINCT FROM p_tenant_id THEN
  RAISE EXCEPTION 'Tenant context mismatch';
 END IF;
 IF p_lease_seconds NOT BETWEEN 30 AND 900 THEN RAISE EXCEPTION 'Invalid lease duration'; END IF;
 UPDATE analytics_report_runs
    SET heartbeat_at=clock_timestamp(),
        lease_expires_at=clock_timestamp()+make_interval(secs=>p_lease_seconds)
  WHERE tenant_id=p_tenant_id AND company_id=p_company_id AND id=p_run_id
    AND status='RUNNING' AND worker_id=p_worker_id
    AND lease_expires_at>clock_timestamp();
 GET DIAGNOSTICS changed=ROW_COUNT;
 RETURN changed=1;
END $heartbeat$;

CREATE OR REPLACE FUNCTION recover_expired_analytics_report_runs(
 p_tenant_id uuid,p_company_id uuid
)
RETURNS integer LANGUAGE plpgsql SECURITY INVOKER AS $recover$
DECLARE changed integer;
BEGIN
 IF nullif(current_setting('app.tenant_id',true),'')::uuid IS DISTINCT FROM p_tenant_id THEN
  RAISE EXCEPTION 'Tenant context mismatch';
 END IF;
 UPDATE analytics_report_runs
    SET status=CASE WHEN attempt_count>=max_attempts THEN 'FAILED' ELSE 'QUEUED' END,
        started_at=CASE WHEN attempt_count>=max_attempts THEN started_at ELSE NULL END,
        finished_at=CASE WHEN attempt_count>=max_attempts THEN clock_timestamp() ELSE NULL END,
        error_code=CASE WHEN attempt_count>=max_attempts THEN 'WORKER_LEASE_EXHAUSTED' ELSE NULL END,
        last_error_code='WORKER_LEASE_EXPIRED',
        worker_id=NULL,lease_expires_at=NULL,heartbeat_at=NULL,
        next_attempt_at=clock_timestamp()+make_interval(secs=>LEAST(300,(5*power(2,LEAST(attempt_count,6)))::integer))
  WHERE tenant_id=p_tenant_id AND company_id=p_company_id
    AND status='RUNNING' AND lease_expires_at<=clock_timestamp();
 GET DIAGNOSTICS changed=ROW_COUNT;
 RETURN changed;
END $recover$;

GRANT EXECUTE ON FUNCTION claim_next_analytics_report_run(uuid,uuid,varchar,integer) TO samaneh_runtime;
GRANT EXECUTE ON FUNCTION heartbeat_analytics_report_run(uuid,uuid,uuid,varchar,integer) TO samaneh_runtime;
GRANT EXECUTE ON FUNCTION recover_expired_analytics_report_runs(uuid,uuid) TO samaneh_runtime;

COMMIT;

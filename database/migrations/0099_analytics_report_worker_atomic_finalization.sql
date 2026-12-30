-- Stage 8 batch 51: lease-owner guarded atomic report finalization.
BEGIN;

CREATE OR REPLACE FUNCTION complete_analytics_report_worker_run(
 p_tenant_id uuid,p_company_id uuid,p_run_id uuid,p_worker_id varchar,
 p_result jsonb,p_actor_id uuid
)
RETURNS boolean
LANGUAGE plpgsql
SECURITY INVOKER
AS $complete$
DECLARE v_report_id uuid; v_version_id uuid; v_rows integer;
BEGIN
 IF nullif(current_setting('app.tenant_id',true),'')::uuid IS DISTINCT FROM p_tenant_id THEN
  RAISE EXCEPTION 'Tenant context mismatch';
 END IF;
 IF p_worker_id IS NULL OR length(btrim(p_worker_id)) NOT BETWEEN 1 AND 120 THEN
  RAISE EXCEPTION 'Invalid worker identifier';
 END IF;
 IF p_actor_id IS NULL OR p_result IS NULL OR jsonb_typeof(p_result)<>'array' THEN
  RAISE EXCEPTION 'Invalid report result';
 END IF;
 v_rows:=jsonb_array_length(p_result);
 IF v_rows>1000 THEN RAISE EXCEPTION 'Report row limit exceeded'; END IF;

 SELECT report_id,report_version_id INTO v_report_id,v_version_id
   FROM analytics_report_runs
  WHERE tenant_id=p_tenant_id AND company_id=p_company_id AND id=p_run_id
    AND status='RUNNING' AND worker_id=p_worker_id
    AND lease_expires_at>clock_timestamp()
  FOR UPDATE;
 IF NOT FOUND THEN RETURN false; END IF;

 INSERT INTO analytics_report_run_results(tenant_id,company_id,run_id,result_json)
 VALUES(p_tenant_id,p_company_id,p_run_id,p_result);

 UPDATE analytics_report_runs
    SET status='SUCCEEDED',finished_at=clock_timestamp(),
        result_storage_key='db://analytics_report_run_results/'||p_run_id,
        result_row_count=v_rows,worker_id=NULL,lease_expires_at=NULL,heartbeat_at=NULL,
        error_code=NULL,last_error_code=NULL
  WHERE tenant_id=p_tenant_id AND company_id=p_company_id AND id=p_run_id;

 INSERT INTO audit_events(tenant_id,company_id,actor_id,event_type,entity_type,entity_id,payload)
 VALUES(p_tenant_id,p_company_id,p_actor_id,'ANALYTICS_REPORT_RUN_FINISHED',
        'ANALYTICS_REPORT_RUN',p_run_id,
        jsonb_build_object('reportId',v_report_id,'versionId',v_version_id,'rowCount',v_rows,'status','SUCCEEDED'));
 RETURN true;
END $complete$;

CREATE OR REPLACE FUNCTION fail_analytics_report_worker_run(
 p_tenant_id uuid,p_company_id uuid,p_run_id uuid,p_worker_id varchar,
 p_error_code varchar,p_actor_id uuid
)
RETURNS boolean
LANGUAGE plpgsql
SECURITY INVOKER
AS $fail$
DECLARE v_report_id uuid; v_version_id uuid;
BEGIN
 IF nullif(current_setting('app.tenant_id',true),'')::uuid IS DISTINCT FROM p_tenant_id THEN
  RAISE EXCEPTION 'Tenant context mismatch';
 END IF;
 IF p_worker_id IS NULL OR length(btrim(p_worker_id)) NOT BETWEEN 1 AND 120 THEN
  RAISE EXCEPTION 'Invalid worker identifier';
 END IF;
 IF p_actor_id IS NULL OR p_error_code IS NULL OR p_error_code !~ '^[A-Z0-9_]{1,80}$' THEN
  RAISE EXCEPTION 'Invalid report failure metadata';
 END IF;

 SELECT report_id,report_version_id INTO v_report_id,v_version_id
   FROM analytics_report_runs
  WHERE tenant_id=p_tenant_id AND company_id=p_company_id AND id=p_run_id
    AND status='RUNNING' AND worker_id=p_worker_id
    AND lease_expires_at>clock_timestamp()
  FOR UPDATE;
 IF NOT FOUND THEN RETURN false; END IF;

 UPDATE analytics_report_runs
    SET status='FAILED',finished_at=clock_timestamp(),error_code=p_error_code,
        last_error_code=p_error_code,worker_id=NULL,lease_expires_at=NULL,heartbeat_at=NULL
  WHERE tenant_id=p_tenant_id AND company_id=p_company_id AND id=p_run_id;

 INSERT INTO audit_events(tenant_id,company_id,actor_id,event_type,entity_type,entity_id,payload)
 VALUES(p_tenant_id,p_company_id,p_actor_id,'ANALYTICS_REPORT_RUN_FINISHED',
        'ANALYTICS_REPORT_RUN',p_run_id,
        jsonb_build_object('reportId',v_report_id,'versionId',v_version_id,'status','FAILED','errorCode',p_error_code));
 RETURN true;
END $fail$;

REVOKE ALL ON FUNCTION complete_analytics_report_worker_run(uuid,uuid,uuid,varchar,jsonb,uuid) FROM PUBLIC;
REVOKE ALL ON FUNCTION fail_analytics_report_worker_run(uuid,uuid,uuid,varchar,varchar,uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION complete_analytics_report_worker_run(uuid,uuid,uuid,varchar,jsonb,uuid) TO samaneh_runtime;
GRANT EXECUTE ON FUNCTION fail_analytics_report_worker_run(uuid,uuid,uuid,varchar,varchar,uuid) TO samaneh_runtime;

COMMIT;

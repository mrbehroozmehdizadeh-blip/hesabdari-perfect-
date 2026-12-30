-- Stage 8 batch 52: expose a claimed run's immutable execution envelope to its lease owner.
BEGIN;

CREATE OR REPLACE FUNCTION get_claimed_analytics_report_worker_run(
 p_tenant_id uuid,p_company_id uuid,p_run_id uuid,p_worker_id varchar
)
RETURNS TABLE(
 run_id uuid,report_id uuid,report_version_id uuid,requested_by uuid,
 parameters jsonb,query_spec jsonb,report_sensitivity varchar,attempt_count integer
)
LANGUAGE plpgsql
STABLE
SECURITY INVOKER
AS $claimed_run$
BEGIN
 IF nullif(current_setting('app.tenant_id',true),'')::uuid IS DISTINCT FROM p_tenant_id THEN
  RAISE EXCEPTION 'Tenant context mismatch';
 END IF;
 IF p_worker_id IS NULL OR length(btrim(p_worker_id)) NOT BETWEEN 1 AND 120 THEN
  RAISE EXCEPTION 'Invalid worker identifier';
 END IF;

 RETURN QUERY
 SELECT r.id,r.report_id,r.report_version_id,r.requested_by,r.parameters,
        v.query_spec,d.sensitivity,r.attempt_count
   FROM analytics_report_runs r
   JOIN analytics_report_versions v
     ON v.tenant_id=r.tenant_id AND v.company_id=r.company_id
    AND v.report_id=r.report_id AND v.id=r.report_version_id
   JOIN analytics_report_definitions d
     ON d.tenant_id=r.tenant_id AND d.company_id=r.company_id AND d.id=r.report_id
  WHERE r.tenant_id=p_tenant_id AND r.company_id=p_company_id AND r.id=p_run_id
    AND r.status='RUNNING' AND r.worker_id=p_worker_id
    AND r.lease_expires_at>clock_timestamp()
    AND v.status='PUBLISHED' AND d.status='ACTIVE';
END $claimed_run$;

REVOKE ALL ON FUNCTION get_claimed_analytics_report_worker_run(uuid,uuid,uuid,varchar) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION get_claimed_analytics_report_worker_run(uuid,uuid,uuid,varchar) TO samaneh_runtime;

COMMIT;

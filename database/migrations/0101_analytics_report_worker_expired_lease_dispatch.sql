-- Stage 8 batch 56: dispatch scopes that need expired-lease recovery as well as new work.
BEGIN;

CREATE OR REPLACE FUNCTION list_analytics_report_worker_scopes()
RETURNS TABLE(tenant_id uuid, company_id uuid)
LANGUAGE sql
VOLATILE
SECURITY DEFINER
SET search_path = pg_catalog, public
SET row_security = off
AS $worker_scopes$
  SELECT DISTINCT r.tenant_id, r.company_id
    FROM public.analytics_report_runs AS r
   WHERE (
       (r.status = 'QUEUED'
        AND r.next_attempt_at <= clock_timestamp()
        AND r.attempt_count < r.max_attempts)
       OR
       (r.status = 'RUNNING'
        AND r.lease_expires_at <= clock_timestamp())
   )
   ORDER BY r.tenant_id, r.company_id
   LIMIT 5000
$worker_scopes$;

REVOKE ALL ON FUNCTION list_analytics_report_worker_scopes() FROM PUBLIC;
GRANT EXECUTE ON FUNCTION list_analytics_report_worker_scopes() TO samaneh_runtime;

COMMIT;

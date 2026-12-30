-- Stage 8 batch 50: expose only tenant/company queue scopes to the trusted worker.
-- The worker then sets app.tenant_id and uses the existing SECURITY INVOKER lease functions.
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
   WHERE r.status = 'QUEUED'
     AND r.next_attempt_at <= clock_timestamp()
     AND r.attempt_count < r.max_attempts
   ORDER BY r.tenant_id, r.company_id
   LIMIT 5000
$worker_scopes$;

-- No application caller receives report contents or actor/parameter data here.
-- This narrow function returns only tenant/company identifiers for eligible queue scopes.
REVOKE ALL ON FUNCTION list_analytics_report_worker_scopes() FROM PUBLIC;
GRANT EXECUTE ON FUNCTION list_analytics_report_worker_scopes() TO samaneh_runtime;

COMMIT;

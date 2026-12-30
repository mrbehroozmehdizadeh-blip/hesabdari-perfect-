-- Stage 8 Batch 49: lease-based claiming, heartbeat, and expired-worker recovery.
BEGIN;
DO $analytics_worker_test$
DECLARE
 t uuid:=gen_random_uuid(); c uuid:=gen_random_uuid(); actor uuid:=gen_random_uuid();
 report uuid:=gen_random_uuid(); version_id uuid:=gen_random_uuid(); run_id uuid:=gen_random_uuid();
 claimed record; recovered integer;
BEGIN
 INSERT INTO tenants(id,tenant_code,display_name) VALUES(t,'AW-'||replace(t::text,'-',''),'Analytics worker test');
 PERFORM set_config('app.tenant_id',t::text,true);
 INSERT INTO companies(id,tenant_id,company_code,legal_name,functional_currency)
 VALUES(c,t,'AW-TEST','Analytics worker test','IRR');
 INSERT INTO analytics_report_definitions(id,tenant_id,company_id,report_code,report_name,owner_user_id,created_by)
 VALUES(report,t,c,'WORKER_TEST','گزارش آزمون صف',actor,actor);
 INSERT INTO analytics_report_versions(id,tenant_id,company_id,report_id,version_number,query_spec,parameter_schema,output_schema,created_by)
 VALUES(version_id,t,c,report,1,'{"source":"general_ledger","dimensions":["account"],"measures":["debit"]}'::jsonb,
  '{"asOfDate":{"type":"date","required":true}}'::jsonb,'{"columns":["debit"]}'::jsonb,actor);
 UPDATE analytics_report_versions SET status='PUBLISHED',published_by=actor,published_at=now() WHERE id=version_id;
 UPDATE analytics_report_definitions SET status='ACTIVE',current_version=1 WHERE id=report;
 INSERT INTO analytics_report_runs(id,tenant_id,company_id,report_id,report_version_id,requested_by,parameters,max_attempts)
 VALUES(run_id,t,c,report,version_id,actor,'{"asOfDate":"2026-12-30"}'::jsonb,2);

 SELECT * INTO claimed FROM claim_next_analytics_report_run(t,c,'worker-test-1',60);
 IF claimed.run_id IS DISTINCT FROM run_id OR claimed.attempt_count<>1 THEN
  RAISE EXCEPTION 'Queued report run was not claimed atomically';
 END IF;
 IF NOT heartbeat_analytics_report_run(t,c,run_id,'worker-test-1',60) THEN
  RAISE EXCEPTION 'Active worker could not extend its own lease';
 END IF;
 IF heartbeat_analytics_report_run(t,c,run_id,'different-worker',60) THEN
  RAISE EXCEPTION 'Another worker extended a lease it does not own';
 END IF;

 UPDATE analytics_report_runs SET lease_expires_at=clock_timestamp()-interval '1 second'
  WHERE tenant_id=t AND company_id=c AND id=run_id;
 recovered:=recover_expired_analytics_report_runs(t,c);
 IF recovered<>1 OR NOT EXISTS(
  SELECT 1 FROM analytics_report_runs WHERE id=run_id AND status='QUEUED'
    AND attempt_count=1 AND worker_id IS NULL AND lease_expires_at IS NULL
 ) THEN
  RAISE EXCEPTION 'Expired first attempt was not safely returned to the queue';
 END IF;

 -- Recovery applies production backoff. Advance the test fixture to the retry boundary
 -- so the second claim is deterministic without sleeping or weakening queue semantics.
 UPDATE analytics_report_runs SET next_attempt_at=clock_timestamp()
  WHERE tenant_id=t AND company_id=c AND id=run_id AND status='QUEUED';

 SELECT * INTO claimed FROM claim_next_analytics_report_run(t,c,'worker-test-2',60);
 IF claimed.run_id IS DISTINCT FROM run_id OR claimed.attempt_count<>2 THEN
  RAISE EXCEPTION 'Recovered report run was not claimed for its second attempt';
 END IF;
 UPDATE analytics_report_runs SET lease_expires_at=clock_timestamp()-interval '1 second'
  WHERE tenant_id=t AND company_id=c AND id=run_id;
 recovered:=recover_expired_analytics_report_runs(t,c);
 IF recovered<>1 OR NOT EXISTS(
  SELECT 1 FROM analytics_report_runs WHERE id=run_id AND status='FAILED'
    AND error_code='WORKER_LEASE_EXHAUSTED' AND finished_at IS NOT NULL
 ) THEN
  RAISE EXCEPTION 'Exhausted report run was not terminally failed';
 END IF;
END $analytics_worker_test$;
ROLLBACK;

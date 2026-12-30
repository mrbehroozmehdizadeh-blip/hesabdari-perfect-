-- Stage 8 batch 53: claimed execution payload is visible only to the current unexpired lease owner.
BEGIN;
DO $analytics_worker_payload_test$
DECLARE
 t uuid:=gen_random_uuid(); c uuid:=gen_random_uuid(); actor uuid:=gen_random_uuid();
 report uuid:=gen_random_uuid(); version_id uuid:=gen_random_uuid(); run_id uuid:=gen_random_uuid();
 found_run uuid; found_report uuid; found_version uuid; found_actor uuid;
 found_parameters jsonb; found_query jsonb; found_sensitivity varchar; found_attempt integer;
BEGIN
 INSERT INTO tenants(id,tenant_code,display_name) VALUES(t,'AP-'||replace(t::text,'-',''),'Analytics payload test');
 PERFORM set_config('app.tenant_id',t::text,true);
 INSERT INTO companies(id,tenant_id,company_code,legal_name,functional_currency)
 VALUES(c,t,'AP-TEST','Analytics payload test','IRR');
 INSERT INTO analytics_report_definitions(id,tenant_id,company_id,report_code,report_name,sensitivity,owner_user_id,created_by)
 VALUES(report,t,c,'PAYLOAD_TEST','گزارش آزمون بسته اجرا','CONFIDENTIAL',actor,actor);
 INSERT INTO analytics_report_versions(id,tenant_id,company_id,report_id,version_number,query_spec,parameter_schema,output_schema,created_by)
 VALUES(version_id,t,c,report,1,'{"source":"general_ledger","dimensions":["account"],"measures":["debit"]}'::jsonb,
  '{"asOfDate":{"type":"date","required":true}}'::jsonb,'{"columns":["debit"]}'::jsonb,actor);
 UPDATE analytics_report_versions SET status='PUBLISHED',published_by=actor,published_at=now() WHERE id=version_id;
 UPDATE analytics_report_definitions SET status='ACTIVE',current_version=1 WHERE id=report;
 INSERT INTO analytics_report_runs(id,tenant_id,company_id,report_id,report_version_id,requested_by,parameters)
 VALUES(run_id,t,c,report,version_id,actor,'{"asOfDate":"2026-12-30"}'::jsonb);

 PERFORM * FROM claim_next_analytics_report_run(t,c,'payload-worker',60);
 SELECT x.run_id,x.report_id,x.report_version_id,x.requested_by,x.parameters,x.query_spec,x.report_sensitivity,x.attempt_count
   INTO found_run,found_report,found_version,found_actor,found_parameters,found_query,found_sensitivity,found_attempt
   FROM get_claimed_analytics_report_worker_run(t,c,run_id,'payload-worker'::varchar) x;
 IF found_run IS DISTINCT FROM run_id OR found_report IS DISTINCT FROM report OR
    found_version IS DISTINCT FROM version_id OR found_actor IS DISTINCT FROM actor OR
    found_parameters->>'asOfDate' IS DISTINCT FROM '2026-12-30' OR
    found_query->>'source' IS DISTINCT FROM 'general_ledger' OR
    found_sensitivity IS DISTINCT FROM 'CONFIDENTIAL' OR found_attempt IS DISTINCT FROM 1 THEN
  RAISE EXCEPTION 'Lease owner did not receive the complete immutable report execution envelope';
 END IF;
 IF EXISTS(SELECT 1 FROM get_claimed_analytics_report_worker_run(t,c,run_id,'other-worker'::varchar)) THEN
  RAISE EXCEPTION 'A non-owner worker read another worker execution envelope';
 END IF;
 UPDATE analytics_report_runs SET lease_expires_at=clock_timestamp()-interval '1 second' WHERE id=run_id;
 IF EXISTS(SELECT 1 FROM get_claimed_analytics_report_worker_run(t,c,run_id,'payload-worker'::varchar)) THEN
  RAISE EXCEPTION 'An expired lease owner read a report execution envelope';
 END IF;
END $analytics_worker_payload_test$;
ROLLBACK;

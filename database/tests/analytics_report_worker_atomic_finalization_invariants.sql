-- Stage 8 batch 51: only the current lease owner can atomically finalize a report run.
BEGIN;
DO $analytics_worker_finalize_test$
DECLARE
 t uuid:=gen_random_uuid(); c uuid:=gen_random_uuid(); actor uuid:=gen_random_uuid();
 report uuid:=gen_random_uuid(); version_id uuid:=gen_random_uuid();
 run_ok uuid:=gen_random_uuid(); run_fail uuid:=gen_random_uuid(); ok boolean;
BEGIN
 INSERT INTO tenants(id,tenant_code,display_name) VALUES(t,'AF-'||replace(t::text,'-',''),'Analytics finalize test');
 PERFORM set_config('app.tenant_id',t::text,true);
 INSERT INTO companies(id,tenant_id,company_code,legal_name,functional_currency)
 VALUES(c,t,'AF-TEST','Analytics finalize test','IRR');
 INSERT INTO analytics_report_definitions(id,tenant_id,company_id,report_code,report_name,owner_user_id,created_by)
 VALUES(report,t,c,'FINALIZE_TEST','گزارش آزمون خاتمه',actor,actor);
 INSERT INTO analytics_report_versions(id,tenant_id,company_id,report_id,version_number,query_spec,parameter_schema,output_schema,created_by)
 VALUES(version_id,t,c,report,1,'{"source":"general_ledger","dimensions":["account"],"measures":["debit"]}'::jsonb,
  '{"asOfDate":{"type":"date","required":true}}'::jsonb,'{"columns":["debit"]}'::jsonb,actor);
 UPDATE analytics_report_versions SET status='PUBLISHED',published_by=actor,published_at=now() WHERE id=version_id;
 UPDATE analytics_report_definitions SET status='ACTIVE',current_version=1 WHERE id=report;
 INSERT INTO analytics_report_runs(id,tenant_id,company_id,report_id,report_version_id,requested_by,parameters,requested_at)
 VALUES(run_ok,t,c,report,version_id,actor,'{"asOfDate":"2026-12-30"}'::jsonb,clock_timestamp()-interval '1 minute'),
       (run_fail,t,c,report,version_id,actor,'{"asOfDate":"2026-12-30"}'::jsonb,clock_timestamp());

 PERFORM * FROM claim_next_analytics_report_run(t,c,'finalize-worker',60);
 ok:=complete_analytics_report_worker_run(t,c,run_ok,'finalize-worker','[{"debit":10}]'::jsonb,actor);
 IF NOT ok OR NOT EXISTS(SELECT 1 FROM analytics_report_runs WHERE id=run_ok AND status='SUCCEEDED' AND result_row_count=1)
    OR NOT EXISTS(SELECT 1 FROM analytics_report_run_results WHERE run_id=run_ok AND result_json='[{"debit":10}]'::jsonb) THEN
  RAISE EXCEPTION 'Successful worker finalization did not atomically persist result and status';
 END IF;
 IF complete_analytics_report_worker_run(t,c,run_ok,'finalize-worker','[]'::jsonb,actor) THEN
  RAISE EXCEPTION 'Terminal report run was finalized twice';
 END IF;

 PERFORM * FROM claim_next_analytics_report_run(t,c,'failure-worker',60);
 ok:=fail_analytics_report_worker_run(t,c,run_fail,'failure-worker','REPORT_QUERY_FAILED',actor);
 IF NOT ok OR NOT EXISTS(SELECT 1 FROM analytics_report_runs WHERE id=run_fail AND status='FAILED' AND error_code='REPORT_QUERY_FAILED') THEN
  RAISE EXCEPTION 'Worker failure was not recorded with terminal status';
 END IF;
 IF fail_analytics_report_worker_run(t,c,run_fail,'failure-worker','OTHER_ERROR',actor) THEN
  RAISE EXCEPTION 'Terminal failed report run was finalized twice';
 END IF;
END $analytics_worker_finalize_test$;
ROLLBACK;

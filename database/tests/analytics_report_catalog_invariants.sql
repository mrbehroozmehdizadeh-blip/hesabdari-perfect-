-- Rollback-only report catalog/version/run invariants.
BEGIN;
DO $analytics_test$
DECLARE
 t uuid:=gen_random_uuid(); c uuid:=gen_random_uuid(); actor uuid:=gen_random_uuid();
 report uuid:=gen_random_uuid(); version_id uuid:=gen_random_uuid(); run_id uuid:=gen_random_uuid();
BEGIN
 INSERT INTO tenants(id,tenant_code,display_name) VALUES(t,'AN-'||replace(t::text,'-',''),'Analytics catalog test');
 PERFORM set_config('app.tenant_id',t::text,true);
 INSERT INTO companies(id,tenant_id,company_code,legal_name,functional_currency)
 VALUES(c,t,'AN-TEST','Analytics test company','IRR');
 INSERT INTO analytics_report_definitions(id,tenant_id,company_id,report_code,report_name,owner_user_id,created_by)
 VALUES(report,t,c,'GL_TRIAL_BALANCE','تراز آزمایشی',actor,actor);
 INSERT INTO analytics_report_versions(id,tenant_id,company_id,report_id,version_number,query_spec,parameter_schema,output_schema,created_by)
 VALUES(version_id,t,c,report,1,'{"source":"general_ledger","dimensions":["account"],"measures":["debit","credit"]}'::jsonb,
  '{"asOfDate":{"type":"date","required":true}}'::jsonb,'{"columns":["account","debit","credit"]}'::jsonb,actor);
 UPDATE analytics_report_versions SET status='PUBLISHED',published_by=actor,published_at=now()
 WHERE tenant_id=t AND company_id=c AND id=version_id;
 UPDATE analytics_report_definitions SET status='ACTIVE',current_version=1 WHERE id=report;
 INSERT INTO analytics_report_runs(id,tenant_id,company_id,report_id,report_version_id,requested_by,parameters)
 VALUES(run_id,t,c,report,version_id,actor,'{"asOfDate":"2026-12-31"}'::jsonb);
 UPDATE analytics_report_runs SET status='RUNNING',started_at=now() WHERE id=run_id;
 UPDATE analytics_report_runs SET status='SUCCEEDED',finished_at=now(),result_storage_key='test/tenant/report/result.json',result_row_count=12 WHERE id=run_id;
 IF (SELECT status FROM analytics_report_runs WHERE id=run_id)<>'SUCCEEDED' THEN RAISE EXCEPTION 'Report run did not complete'; END IF;
 BEGIN
  UPDATE analytics_report_versions SET query_spec='{"source":"unsafe"}'::jsonb WHERE id=version_id;
  RAISE EXCEPTION 'Published report version mutation was accepted';
 EXCEPTION WHEN raise_exception THEN
  IF SQLERRM='Published report version mutation was accepted' THEN RAISE; END IF;
 END;
 BEGIN
  UPDATE analytics_report_runs SET status='QUEUED' WHERE id=run_id;
  RAISE EXCEPTION 'Invalid report run state reversal was accepted';
 EXCEPTION WHEN raise_exception THEN
  IF SQLERRM='Invalid report run state reversal was accepted' THEN RAISE; END IF;
 END;
 PERFORM set_config('app.test_analytics_tenant',t::text,true);
END $analytics_test$;
SELECT set_config('app.tenant_id',gen_random_uuid()::text,true);
SET LOCAL ROLE samaneh_runtime;
DO $analytics_rls_test$
BEGIN
 IF EXISTS(SELECT 1 FROM analytics_report_definitions WHERE tenant_id=current_setting('app.test_analytics_tenant')::uuid)
  OR EXISTS(SELECT 1 FROM analytics_report_versions WHERE tenant_id=current_setting('app.test_analytics_tenant')::uuid)
  OR EXISTS(SELECT 1 FROM analytics_report_runs WHERE tenant_id=current_setting('app.test_analytics_tenant')::uuid)
 THEN RAISE EXCEPTION 'Analytics report catalog tenant isolation leaked another tenant'; END IF;
END $analytics_rls_test$;
ROLLBACK;

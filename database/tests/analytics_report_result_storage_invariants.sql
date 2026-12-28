-- Rollback-only analytics result storage, referential integrity and tenant isolation.
BEGIN;
DO $$
DECLARE
 t uuid:='faaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa';
 c uuid:='faaaaaaa-aaaa-4aaa-8aaa-aaaaaaaa0001';
 actor uuid:='faaaaaaa-aaaa-4aaa-8aaa-aaaaaaaa0002';
 report uuid:=gen_random_uuid(); version_id uuid:=gen_random_uuid(); v_run_id uuid:=gen_random_uuid(); blocked boolean:=false;
BEGIN
 INSERT INTO tenants(id,tenant_code,display_name) VALUES(t,'AN-RESULT-RLS','Analytics result test');
 PERFORM set_config('app.tenant_id',t::text,true);
 INSERT INTO companies(id,tenant_id,company_code,legal_name,functional_currency)
 VALUES(c,t,'AN-RESULT','Analytics result company','IRR');
 INSERT INTO analytics_report_definitions(id,tenant_id,company_id,report_code,report_name,owner_user_id,created_by)
 VALUES(report,t,c,'AN_RESULT_TEST','Analytics result test',actor,actor);
 INSERT INTO analytics_report_versions(id,tenant_id,company_id,report_id,version_number,query_spec,created_by,published_by,published_at,status)
 VALUES(version_id,t,c,report,1,'{"source":"general_ledger","dimensions":["account"],"measures":["debit","credit"]}',actor,actor,now(),'PUBLISHED');
 UPDATE analytics_report_definitions SET status='ACTIVE',current_version=1 WHERE id=report;
 INSERT INTO analytics_report_runs(id,tenant_id,company_id,report_id,report_version_id,requested_by,parameters)
 VALUES(v_run_id,t,c,report,version_id,actor,'{"asOfDate":"2026-12-31"}');
 UPDATE analytics_report_runs SET status='RUNNING',started_at=now() WHERE id=v_run_id;
 INSERT INTO analytics_report_run_results(tenant_id,company_id,run_id,result_json)
 VALUES(t,c,v_run_id,'[{"accountCode":"100","debit":125.00,"credit":0}]');
 BEGIN
  UPDATE analytics_report_run_results SET result_json='[]' WHERE tenant_id=t AND company_id=c AND run_id=v_run_id;
 EXCEPTION WHEN raise_exception THEN blocked:=true;
 END;
 IF NOT blocked THEN RAISE EXCEPTION 'Analytics report result was mutable'; END IF;
 blocked:=false;
 BEGIN
  DELETE FROM analytics_report_run_results WHERE tenant_id=t AND company_id=c AND run_id=v_run_id;
 EXCEPTION WHEN raise_exception THEN blocked:=true;
 END;
 IF NOT blocked THEN RAISE EXCEPTION 'Analytics report result could be deleted'; END IF;
 UPDATE analytics_report_runs SET status='SUCCEEDED',finished_at=now(),
  result_storage_key='db://analytics_report_run_results/'||v_run_id::text,result_row_count=1 WHERE id=v_run_id;
 IF NOT EXISTS(SELECT 1 FROM analytics_report_run_results WHERE tenant_id=t AND company_id=c AND run_id=v_run_id) THEN
  RAISE EXCEPTION 'Analytics report result was not stored';
 END IF;
 PERFORM set_config('app.test_analytics_result_tenant',t::text,true);
END $$;
SET LOCAL ROLE samaneh_runtime;
SELECT set_config('app.tenant_id','fbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb',true);
DO $$
BEGIN
 IF EXISTS(SELECT 1 FROM analytics_report_run_results WHERE tenant_id=current_setting('app.test_analytics_result_tenant')::uuid) THEN
  RAISE EXCEPTION 'Analytics result tenant isolation leaked another tenant data';
 END IF;
END $$;
RESET ROLE;
ROLLBACK;

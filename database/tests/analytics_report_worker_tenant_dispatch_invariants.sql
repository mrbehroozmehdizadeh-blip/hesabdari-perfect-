-- Stage 8 batch 50: tenant dispatch exposes only eligible queue scopes.
BEGIN;
DO $analytics_worker_dispatch_test$
DECLARE
 t uuid:=gen_random_uuid(); c uuid:=gen_random_uuid(); actor uuid:=gen_random_uuid();
 report uuid:=gen_random_uuid(); version_id uuid:=gen_random_uuid(); run_id uuid:=gen_random_uuid();
 scopes integer; matching integer;
BEGIN
 INSERT INTO tenants(id,tenant_code,display_name) VALUES(t,'AD-'||replace(t::text,'-',''),'Analytics dispatch test');
 PERFORM set_config('app.tenant_id',t::text,true);
 INSERT INTO companies(id,tenant_id,company_code,legal_name,functional_currency)
 VALUES(c,t,'AD-TEST','Analytics dispatch test','IRR');
 INSERT INTO analytics_report_definitions(id,tenant_id,company_id,report_code,report_name,owner_user_id,created_by)
 VALUES(report,t,c,'DISPATCH_TEST','گزارش آزمون توزیع کار',actor,actor);
 INSERT INTO analytics_report_versions(id,tenant_id,company_id,report_id,version_number,query_spec,parameter_schema,output_schema,created_by)
 VALUES(version_id,t,c,report,1,'{"source":"general_ledger","dimensions":["account"],"measures":["debit"]}'::jsonb,
  '{"asOfDate":{"type":"date","required":true}}'::jsonb,'{"columns":["debit"]}'::jsonb,actor);
 UPDATE analytics_report_versions SET status='PUBLISHED',published_by=actor,published_at=now() WHERE id=version_id;
 UPDATE analytics_report_definitions SET status='ACTIVE',current_version=1 WHERE id=report;
 INSERT INTO analytics_report_runs(id,tenant_id,company_id,report_id,report_version_id,requested_by,parameters)
 VALUES(run_id,t,c,report,version_id,actor,'{"asOfDate":"2026-12-30"}'::jsonb);

 SELECT count(*) INTO scopes FROM list_analytics_report_worker_scopes();
 SELECT count(*) INTO matching FROM list_analytics_report_worker_scopes() s
  WHERE s.tenant_id=t AND s.company_id=c;
 IF matching<>1 THEN
  RAISE EXCEPTION 'Eligible tenant/company queue scope was not discoverable';
 END IF;

 UPDATE analytics_report_runs SET next_attempt_at=clock_timestamp()+interval '1 hour'
  WHERE tenant_id=t AND company_id=c AND id=run_id;
 IF EXISTS(SELECT 1 FROM list_analytics_report_worker_scopes() s WHERE s.tenant_id=t AND s.company_id=c) THEN
  RAISE EXCEPTION 'A delayed retry was exposed as immediately claimable';
 END IF;
 IF scopes<1 THEN
  RAISE EXCEPTION 'Worker scope discovery returned no eligible queue scopes';
 END IF;
END $analytics_worker_dispatch_test$;
ROLLBACK;

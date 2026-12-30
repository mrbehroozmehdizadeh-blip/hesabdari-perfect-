-- Stage 8 batch 56: worker dispatch includes expired leases but excludes ineligible scopes.
BEGIN;
DO $worker_dispatch$
DECLARE
 t uuid:=gen_random_uuid();
 c_queued uuid:=gen_random_uuid();
 c_expired uuid:=gen_random_uuid();
 c_ineligible uuid:=gen_random_uuid();
 a uuid:=gen_random_uuid();
 r1 uuid:=gen_random_uuid(); r2 uuid:=gen_random_uuid(); r3 uuid:=gen_random_uuid();
 v1 uuid:=gen_random_uuid(); v2 uuid:=gen_random_uuid(); v3 uuid:=gen_random_uuid();
 run1 uuid:=gen_random_uuid(); run2 uuid:=gen_random_uuid(); run3 uuid:=gen_random_uuid();
 scopes integer; has_queued boolean; has_expired boolean; has_ineligible boolean;
BEGIN
 INSERT INTO tenants(id,tenant_code,display_name)
 VALUES(t,'WD-'||replace(t::text,'-',''),'Worker dispatch regression');
 PERFORM set_config('app.tenant_id',t::text,true);
 INSERT INTO companies(id,tenant_id,company_code,legal_name,functional_currency) VALUES
 (c_queued,t,'WD-Q','Eligible queued scope','IRR'),
 (c_expired,t,'WD-E','Expired lease scope','IRR'),
 (c_ineligible,t,'WD-N','Ineligible scope','IRR');
 INSERT INTO analytics_report_definitions(id,tenant_id,company_id,report_code,report_name,owner_user_id,created_by) VALUES
 (r1,t,c_queued,'WD_Q','Queued report',a,a),
 (r2,t,c_expired,'WD_E','Expired report',a,a),
 (r3,t,c_ineligible,'WD_N','Not eligible report',a,a);
 INSERT INTO analytics_report_versions(id,tenant_id,company_id,report_id,version_number,query_spec,parameter_schema,output_schema,created_by) VALUES
 (v1,t,c_queued,r1,1,'{"source":"general_ledger","dimensions":["account"],"measures":["debit"]}'::jsonb,'{}'::jsonb,'{}'::jsonb,a),
 (v2,t,c_expired,r2,1,'{"source":"general_ledger","dimensions":["account"],"measures":["debit"]}'::jsonb,'{}'::jsonb,'{}'::jsonb,a),
 (v3,t,c_ineligible,r3,1,'{"source":"general_ledger","dimensions":["account"],"measures":["debit"]}'::jsonb,'{}'::jsonb,'{}'::jsonb,a);
 UPDATE analytics_report_versions SET status='PUBLISHED',published_by=a,published_at=now() WHERE tenant_id=t;
 UPDATE analytics_report_definitions SET status='ACTIVE',current_version=1 WHERE tenant_id=t;
 INSERT INTO analytics_report_runs(id,tenant_id,company_id,report_id,report_version_id,requested_by,parameters,status,next_attempt_at)
 VALUES(run1,t,c_queued,r1,v1,a,'{"asOfDate":"2026-12-30"}'::jsonb,'QUEUED',clock_timestamp()-interval '1 second');
 INSERT INTO analytics_report_runs(id,tenant_id,company_id,report_id,report_version_id,requested_by,parameters,status,started_at,
   attempt_count,max_attempts,worker_id,heartbeat_at,lease_expires_at)
 VALUES
 (run2,t,c_expired,r2,v2,a,'{"asOfDate":"2026-12-30"}'::jsonb,'RUNNING',clock_timestamp()-interval '2 minutes',1,3,'stale-worker',
  clock_timestamp()-interval '2 minutes',clock_timestamp()-interval '1 minute'),
 (run3,t,c_ineligible,r3,v3,a,'{"asOfDate":"2026-12-30"}'::jsonb,'QUEUED',0,3,NULL,NULL,NULL);
 UPDATE analytics_report_runs SET next_attempt_at=clock_timestamp()+interval '1 hour' WHERE id=run3;

 SELECT count(*),bool_or(company_id=c_queued),bool_or(company_id=c_expired),bool_or(company_id=c_ineligible)
   INTO scopes,has_queued,has_expired,has_ineligible
   FROM list_analytics_report_worker_scopes() s WHERE s.tenant_id=t;
 IF scopes<>2 OR NOT has_queued OR NOT has_expired OR COALESCE(has_ineligible,false) THEN
  RAISE EXCEPTION 'Worker scope dispatch did not include exactly eligible queued and expired-lease companies';
 END IF;
END $worker_dispatch$;
ROLLBACK;

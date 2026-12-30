-- Stage 8 batch 54: worker operations cannot cross tenant or company boundaries.
BEGIN;
DO $scope$
DECLARE t uuid:=gen_random_uuid(); ot uuid:=gen_random_uuid(); c uuid:=gen_random_uuid(); oc uuid:=gen_random_uuid();
 a uuid:=gen_random_uuid(); r uuid:=gen_random_uuid(); v uuid:=gen_random_uuid(); runid uuid:=gen_random_uuid();
 claimed record; caught boolean;
BEGIN
 INSERT INTO tenants(id,tenant_code,display_name) VALUES(t,'WS-'||replace(t::text,'-',''),'Worker scope'),(ot,'WS-'||replace(ot::text,'-',''),'Other scope');
 PERFORM set_config('app.tenant_id',t::text,true);
 INSERT INTO companies(id,tenant_id,company_code,legal_name,functional_currency) VALUES(c,t,'WS-ONE','Worker scope','IRR'),(oc,t,'WS-TWO','Other scope','IRR');
 INSERT INTO analytics_report_definitions(id,tenant_id,company_id,report_code,report_name,owner_user_id,created_by) VALUES(r,t,c,'WORKER_SCOPE','Worker scope report',a,a);
 INSERT INTO analytics_report_versions(id,tenant_id,company_id,report_id,version_number,query_spec,parameter_schema,output_schema,created_by)
 VALUES(v,t,c,r,1,'{"source":"general_ledger","dimensions":["account"],"measures":["debit"]}'::jsonb,'{"asOfDate":{"type":"date","required":true}}'::jsonb,'{"columns":["debit"]}'::jsonb,a);
 UPDATE analytics_report_versions SET status='PUBLISHED',published_by=a,published_at=now() WHERE id=v;
 UPDATE analytics_report_definitions SET status='ACTIVE',current_version=1 WHERE id=r;
 INSERT INTO analytics_report_runs(id,tenant_id,company_id,report_id,report_version_id,requested_by,parameters)
 VALUES(runid,t,c,r,v,a,'{"asOfDate":"2026-12-30"}'::jsonb);
 SELECT * INTO claimed FROM claim_next_analytics_report_run(t,oc,'scope-worker',60);
 IF claimed.run_id IS NOT NULL THEN RAISE EXCEPTION 'Claim crossed company boundary'; END IF;
 IF EXISTS(SELECT 1 FROM get_claimed_analytics_report_worker_run(t,oc,runid,'scope-worker')) THEN RAISE EXCEPTION 'Payload crossed company boundary'; END IF;
 IF heartbeat_analytics_report_run(t,oc,runid,'scope-worker',60) THEN RAISE EXCEPTION 'Heartbeat crossed company boundary'; END IF;
 IF recover_expired_analytics_report_runs(t,oc)<>0 THEN RAISE EXCEPTION 'Recovery crossed company boundary'; END IF;
 IF complete_analytics_report_worker_run(t,oc,runid,'scope-worker','[]'::jsonb,a) THEN RAISE EXCEPTION 'Completion crossed company boundary'; END IF;
 IF fail_analytics_report_worker_run(t,oc,runid,'scope-worker','TEST_FAILURE',a) THEN RAISE EXCEPTION 'Failure crossed company boundary'; END IF;
 PERFORM set_config('app.tenant_id',ot::text,true);
 caught:=false; BEGIN PERFORM * FROM claim_next_analytics_report_run(t,c,'scope-worker',60); EXCEPTION WHEN raise_exception THEN caught:=true; END;
 IF NOT caught THEN RAISE EXCEPTION 'Claim accepted mismatched tenant context'; END IF;
 caught:=false; BEGIN PERFORM * FROM get_claimed_analytics_report_worker_run(t,c,runid,'scope-worker'); EXCEPTION WHEN raise_exception THEN caught:=true; END;
 IF NOT caught THEN RAISE EXCEPTION 'Payload accepted mismatched tenant context'; END IF;
 caught:=false; BEGIN PERFORM heartbeat_analytics_report_run(t,c,runid,'scope-worker',60); EXCEPTION WHEN raise_exception THEN caught:=true; END;
 IF NOT caught THEN RAISE EXCEPTION 'Heartbeat accepted mismatched tenant context'; END IF;
 caught:=false; BEGIN PERFORM recover_expired_analytics_report_runs(t,c); EXCEPTION WHEN raise_exception THEN caught:=true; END;
 IF NOT caught THEN RAISE EXCEPTION 'Recovery accepted mismatched tenant context'; END IF;
 caught:=false; BEGIN PERFORM complete_analytics_report_worker_run(t,c,runid,'scope-worker','[]'::jsonb,a); EXCEPTION WHEN raise_exception THEN caught:=true; END;
 IF NOT caught THEN RAISE EXCEPTION 'Completion accepted mismatched tenant context'; END IF;
 caught:=false; BEGIN PERFORM fail_analytics_report_worker_run(t,c,runid,'scope-worker','TEST_FAILURE',a); EXCEPTION WHEN raise_exception THEN caught:=true; END;
 IF NOT caught THEN RAISE EXCEPTION 'Failure accepted mismatched tenant context'; END IF;
END $scope$;
ROLLBACK;

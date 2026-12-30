-- Stage 8 batch 55: enforce worker finalization ownership, result cap, and one-way completion.
BEGIN;
DO $finalize$
DECLARE t uuid:=gen_random_uuid(); c uuid:=gen_random_uuid(); a uuid:=gen_random_uuid();
 r uuid:=gen_random_uuid(); v uuid:=gen_random_uuid(); run_ok uuid:=gen_random_uuid(); run_fail uuid:=gen_random_uuid();
 claimed record; too_many jsonb; caught boolean;
BEGIN
 INSERT INTO tenants(id,tenant_code,display_name) VALUES(t,'WF-'||replace(t::text,'-',''),'Worker finalization test');
 PERFORM set_config('app.tenant_id',t::text,true);
 INSERT INTO companies(id,tenant_id,company_code,legal_name,functional_currency) VALUES(c,t,'WF-TEST','Worker finalization test','IRR');
 INSERT INTO analytics_report_definitions(id,tenant_id,company_id,report_code,report_name,owner_user_id,created_by) VALUES(r,t,c,'WORKER_FINALIZE','Worker finalize report',a,a);
 INSERT INTO analytics_report_versions(id,tenant_id,company_id,report_id,version_number,query_spec,parameter_schema,output_schema,created_by)
 VALUES(v,t,c,r,1,'{"source":"general_ledger","dimensions":["account"],"measures":["debit"]}'::jsonb,'{"asOfDate":{"type":"date","required":true}}'::jsonb,'{"columns":["debit"]}'::jsonb,a);
 UPDATE analytics_report_versions SET status='PUBLISHED',published_by=a,published_at=now() WHERE id=v;
 UPDATE analytics_report_definitions SET status='ACTIVE',current_version=1 WHERE id=r;
 INSERT INTO analytics_report_runs(id,tenant_id,company_id,report_id,report_version_id,requested_by,parameters,requested_at)
 VALUES(run_ok,t,c,r,v,a,'{"asOfDate":"2026-12-30"}'::jsonb,now()-interval '2 minutes'),
       (run_fail,t,c,r,v,a,'{"asOfDate":"2026-12-30"}'::jsonb,now()-interval '1 minute');

 SELECT * INTO claimed FROM claim_next_analytics_report_run(t,c,'finalize-worker',60);
 IF claimed.run_id IS DISTINCT FROM run_ok THEN RAISE EXCEPTION 'Unexpected run claimed for successful finalization'; END IF;
 IF complete_analytics_report_worker_run(t,c,run_ok,'not-the-owner','[]'::jsonb,a) THEN
  RAISE EXCEPTION 'Non-owner worker finalized a run';
 END IF;
 SELECT jsonb_agg(jsonb_build_object('row',g)) INTO too_many FROM generate_series(1,1001) g;
 caught:=false;
 BEGIN
  PERFORM complete_analytics_report_worker_run(t,c,run_ok,'finalize-worker',too_many,a);
 EXCEPTION WHEN raise_exception THEN caught:=true;
 END;
 IF NOT caught THEN RAISE EXCEPTION 'Result row limit was not enforced'; END IF;
 IF NOT EXISTS(SELECT 1 FROM analytics_report_runs WHERE id=run_ok AND status='RUNNING' AND worker_id='finalize-worker') THEN
  RAISE EXCEPTION 'Rejected oversized result changed the active lease';
 END IF;
 IF NOT complete_analytics_report_worker_run(t,c,run_ok,'finalize-worker','[]'::jsonb,a) THEN
  RAISE EXCEPTION 'Valid owner could not finalize report';
 END IF;
 IF complete_analytics_report_worker_run(t,c,run_ok,'finalize-worker','[]'::jsonb,a) THEN
  RAISE EXCEPTION 'Duplicate completion was accepted';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM analytics_report_runs WHERE id=run_ok AND status='SUCCEEDED' AND result_row_count=0 AND worker_id IS NULL) THEN
  RAISE EXCEPTION 'Successful completion did not persist terminal state';
 END IF;
 IF (SELECT count(*) FROM analytics_report_run_results WHERE run_id=run_ok)<>1 THEN
  RAISE EXCEPTION 'Successful completion did not persist exactly one result';
 END IF;

 SELECT * INTO claimed FROM claim_next_analytics_report_run(t,c,'failure-worker',60);
 IF claimed.run_id IS DISTINCT FROM run_fail THEN RAISE EXCEPTION 'Unexpected run claimed for failed finalization'; END IF;
 IF fail_analytics_report_worker_run(t,c,run_fail,'not-the-owner','TEST_FAILURE',a) THEN
  RAISE EXCEPTION 'Non-owner worker failed a run';
 END IF;
 IF NOT fail_analytics_report_worker_run(t,c,run_fail,'failure-worker','TEST_FAILURE',a) THEN
  RAISE EXCEPTION 'Lease owner could not fail report';
 END IF;
 IF fail_analytics_report_worker_run(t,c,run_fail,'failure-worker','TEST_FAILURE',a) THEN
  RAISE EXCEPTION 'Duplicate failure finalization was accepted';
 END IF;
END $finalize$;
ROLLBACK;

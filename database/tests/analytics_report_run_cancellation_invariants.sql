-- Stage 8 Batch 47: queued analytics report runs can be cancelled once by their requester.
BEGIN;
DO $analytics_cancel_test$
DECLARE
 t uuid:=gen_random_uuid(); c uuid:=gen_random_uuid(); actor uuid:=gen_random_uuid();
 report uuid:=gen_random_uuid(); version_id uuid:=gen_random_uuid(); queued_run uuid:=gen_random_uuid();
 completed_run uuid:=gen_random_uuid();
BEGIN
 INSERT INTO tenants(id,tenant_code,display_name) VALUES(t,'AC-'||replace(t::text,'-',''),'Analytics cancellation test');
 PERFORM set_config('app.tenant_id',t::text,true);
 INSERT INTO companies(id,tenant_id,company_code,legal_name,functional_currency)
 VALUES(c,t,'AC-TEST','Analytics cancellation test','IRR');
 INSERT INTO analytics_report_definitions(id,tenant_id,company_id,report_code,report_name,owner_user_id,created_by)
 VALUES(report,t,c,'CANCEL_TEST','گزارش آزمون لغو',actor,actor);
 INSERT INTO analytics_report_versions(id,tenant_id,company_id,report_id,version_number,query_spec,parameter_schema,output_schema,created_by)
 VALUES(version_id,t,c,report,1,'{"source":"general_ledger","dimensions":["account"],"measures":["debit"]}'::jsonb,
  '{"asOfDate":{"type":"date","required":true}}'::jsonb,'{"columns":["debit"]}'::jsonb,actor);
 UPDATE analytics_report_versions SET status='PUBLISHED',published_by=actor,published_at=now() WHERE id=version_id;
 UPDATE analytics_report_definitions SET status='ACTIVE',current_version=1 WHERE id=report;

 INSERT INTO analytics_report_runs(id,tenant_id,company_id,report_id,report_version_id,requested_by,parameters)
 VALUES(queued_run,t,c,report,version_id,actor,'{"asOfDate":"2026-12-30"}'::jsonb);
 UPDATE analytics_report_runs
    SET status='CANCELLED',started_at=COALESCE(started_at,requested_at),finished_at=now()
  WHERE id=queued_run AND status='QUEUED';
 IF NOT EXISTS(SELECT 1 FROM analytics_report_runs WHERE id=queued_run AND status='CANCELLED'
               AND started_at IS NOT NULL AND finished_at IS NOT NULL)
 THEN RAISE EXCEPTION 'Queued report run cancellation did not satisfy terminal lifecycle'; END IF;

 BEGIN
  UPDATE analytics_report_runs SET status='QUEUED' WHERE id=queued_run;
  RAISE EXCEPTION 'Cancelled report run was reopened';
 EXCEPTION WHEN raise_exception THEN
  IF SQLERRM='Cancelled report run was reopened' THEN RAISE; END IF;
 END;

 INSERT INTO analytics_report_runs(id,tenant_id,company_id,report_id,report_version_id,requested_by,parameters)
 VALUES(completed_run,t,c,report,version_id,actor,'{"asOfDate":"2026-12-30"}'::jsonb);
 UPDATE analytics_report_runs SET status='RUNNING',started_at=now() WHERE id=completed_run;
 UPDATE analytics_report_runs SET status='FAILED',finished_at=now(),error_code='TEST_FAILURE' WHERE id=completed_run;
 BEGIN
  UPDATE analytics_report_runs SET status='CANCELLED',finished_at=now() WHERE id=completed_run;
  RAISE EXCEPTION 'Terminal report run was modified';
 EXCEPTION WHEN raise_exception THEN
  IF SQLERRM='Terminal report run was modified' THEN RAISE; END IF;
 END;
END $analytics_cancel_test$;
ROLLBACK;

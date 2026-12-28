-- Rollback-only KPI alert rule, evidence, controlled lifecycle and tenant isolation invariants.
BEGIN;
DO $$
DECLARE
 t uuid:='feeeeeee-eeee-4eee-8eee-eeeeeeeeeeee';
 c uuid:='feeeeeee-eeee-4eee-8eee-eeeeeeee0001';
 actor uuid:='feeeeeee-eeee-4eee-8eee-eeeeeeee0002';
 report uuid:=gen_random_uuid(); version_id uuid:=gen_random_uuid(); run_id uuid:=gen_random_uuid();
 kpi uuid:=gen_random_uuid(); snapshot_id uuid:=gen_random_uuid(); rule_id uuid:=gen_random_uuid();
 alert_id uuid:=gen_random_uuid(); history_id uuid:=gen_random_uuid(); blocked boolean:=false;
BEGIN
 INSERT INTO tenants(id,tenant_code,display_name) VALUES(t,'AN-ALERT-TEST','Analytics alert test');
 PERFORM set_config('app.tenant_id',t::text,true);
 INSERT INTO companies(id,tenant_id,company_code,legal_name,functional_currency)
 VALUES(c,t,'AN-ALERT','Analytics alert company','IRR');
 INSERT INTO analytics_report_definitions(id,tenant_id,company_id,report_code,report_name,owner_user_id,created_by)
 VALUES(report,t,c,'AN_ALERT_SOURCE','Alert source report',actor,actor);
 INSERT INTO analytics_report_versions(id,tenant_id,company_id,report_id,version_number,query_spec,parameter_schema,output_schema,
  status,created_by,published_by,published_at)
 VALUES(version_id,t,c,report,1,'{"source":"general_ledger","dimensions":[],"measures":["net"]}',
  '{"asOfDate":{"type":"date","required":true}}','{"columns":["net"]}','PUBLISHED',actor,actor,now());
 UPDATE analytics_report_definitions SET status='ACTIVE',current_version=1 WHERE id=report;
 INSERT INTO analytics_report_runs(id,tenant_id,company_id,report_id,report_version_id,requested_by,status,parameters,started_at,finished_at,
  result_storage_key,result_row_count)
 VALUES(run_id,t,c,report,version_id,actor,'SUCCEEDED','{"asOfDate":"2026-12-31"}',now(),now(),'test/alert-run',1);
 INSERT INTO analytics_kpi_definitions(id,tenant_id,company_id,kpi_code,kpi_name,report_id,report_version_id,measure_code,owner_user_id,created_by)
 VALUES(kpi,t,c,'ALERT_NET_VALUE','Alert net value',report,version_id,'net',actor,actor);
 INSERT INTO analytics_kpi_snapshots(id,tenant_id,company_id,kpi_id,report_run_id,period_start,period_end,value,recorded_by)
 VALUES(snapshot_id,t,c,kpi,run_id,'2026-01-01','2026-12-31',125,actor);
 INSERT INTO analytics_kpi_alert_rules(id,tenant_id,company_id,kpi_id,rule_code,rule_name,operator_code,threshold_value,severity,created_by)
 VALUES(rule_id,t,c,kpi,'NET_ABOVE_100','Net value above threshold','ABOVE',100,'WARNING',actor);
 INSERT INTO analytics_kpi_alert_events(id,tenant_id,company_id,rule_id,kpi_id,snapshot_id,observed_value,threshold_value,severity)
 VALUES(alert_id,t,c,rule_id,kpi,snapshot_id,125,100,'WARNING');
 INSERT INTO analytics_kpi_alert_history(id,tenant_id,company_id,alert_event_id,from_status,to_status,note,changed_by)
 VALUES(history_id,t,c,alert_id,NULL,'OPEN','Alert triggered',actor);
 UPDATE analytics_kpi_alert_events SET status='ACKNOWLEDGED',acknowledged_by=actor,acknowledged_at=now() WHERE id=alert_id;
 INSERT INTO analytics_kpi_alert_history(tenant_id,company_id,alert_event_id,from_status,to_status,note,changed_by)
 VALUES(t,c,alert_id,'OPEN','ACKNOWLEDGED','Reviewed',actor);
 UPDATE analytics_kpi_alert_events SET status='CLOSED',closed_by=actor,closed_at=now() WHERE id=alert_id;
 INSERT INTO analytics_kpi_alert_history(tenant_id,company_id,alert_event_id,from_status,to_status,note,changed_by)
 VALUES(t,c,alert_id,'ACKNOWLEDGED','CLOSED','Resolved',actor);
 BEGIN
  UPDATE analytics_kpi_alert_events SET status='OPEN' WHERE id=alert_id;
  RAISE EXCEPTION 'Invalid KPI alert transition was accepted';
 EXCEPTION WHEN raise_exception THEN
  IF SQLERRM='Invalid KPI alert transition was accepted' THEN RAISE; END IF;
 END;
 blocked:=false;
 BEGIN
  UPDATE analytics_kpi_alert_history SET note='tampered' WHERE id=history_id;
 EXCEPTION WHEN raise_exception THEN blocked:=true;
 END;
 IF NOT blocked THEN RAISE EXCEPTION 'KPI alert history was mutable'; END IF;
 PERFORM set_config('app.test_analytics_alert_tenant',t::text,true);
END $$;
SET LOCAL ROLE samaneh_runtime;
SELECT set_config('app.tenant_id','ffffffff-ffff-4fff-8fff-ffffffffffff',true);
DO $$
BEGIN
 IF EXISTS(SELECT 1 FROM analytics_kpi_alert_rules WHERE tenant_id=current_setting('app.test_analytics_alert_tenant')::uuid)
  OR EXISTS(SELECT 1 FROM analytics_kpi_alert_events WHERE tenant_id=current_setting('app.test_analytics_alert_tenant')::uuid)
  OR EXISTS(SELECT 1 FROM analytics_kpi_alert_history WHERE tenant_id=current_setting('app.test_analytics_alert_tenant')::uuid)
 THEN RAISE EXCEPTION 'KPI alert tenant isolation leaked another tenant data'; END IF;
END $$;
RESET ROLE;
ROLLBACK;

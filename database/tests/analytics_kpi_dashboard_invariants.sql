-- Rollback-only KPI/dashboard lifecycle, report provenance and tenant isolation invariants.
BEGIN;
DO $$
DECLARE
 t uuid:='fccccccc-cccc-4ccc-8ccc-cccccccccccc';
 c uuid:='fccccccc-cccc-4ccc-8ccc-cccccccc0001';
 actor uuid:='fccccccc-cccc-4ccc-8ccc-cccccccc0002';
 report uuid:=gen_random_uuid(); version_id uuid:=gen_random_uuid(); run_id uuid:=gen_random_uuid();
 kpi uuid:=gen_random_uuid(); dashboard uuid:=gen_random_uuid(); dashboard_version uuid:=gen_random_uuid(); blocked boolean:=false;
BEGIN
 INSERT INTO tenants(id,tenant_code,display_name) VALUES(t,'AN-KPI-TEST','Analytics KPI test');
 PERFORM set_config('app.tenant_id',t::text,true);
 INSERT INTO companies(id,tenant_id,company_code,legal_name,functional_currency)
 VALUES(c,t,'AN-KPI','Analytics KPI company','IRR');
 INSERT INTO analytics_report_definitions(id,tenant_id,company_id,report_code,report_name,owner_user_id,created_by)
 VALUES(report,t,c,'AN_KPI_SOURCE','KPI source report',actor,actor);
 INSERT INTO analytics_report_versions(id,tenant_id,company_id,report_id,version_number,query_spec,parameter_schema,output_schema,
  status,created_by,published_by,published_at)
 VALUES(version_id,t,c,report,1,'{"source":"general_ledger","dimensions":[],"measures":["net"]}',
  '{"asOfDate":{"type":"date","required":true}}','{"columns":["net"]}','PUBLISHED',actor,actor,now());
 UPDATE analytics_report_definitions SET status='ACTIVE',current_version=1 WHERE id=report;
 INSERT INTO analytics_report_runs(id,tenant_id,company_id,report_id,report_version_id,requested_by,status,parameters,started_at,finished_at,
  result_storage_key,result_row_count)
 VALUES(run_id,t,c,report,version_id,actor,'SUCCEEDED','{"asOfDate":"2026-12-31"}',now(),now(),'test/result',1);
 INSERT INTO analytics_kpi_definitions(id,tenant_id,company_id,kpi_code,kpi_name,report_id,report_version_id,measure_code,owner_user_id,created_by)
 VALUES(kpi,t,c,'NET_LEDGER_VALUE','Net ledger value',report,version_id,'net',actor,actor);
 INSERT INTO analytics_kpi_snapshots(tenant_id,company_id,kpi_id,report_run_id,period_start,period_end,value,recorded_by)
 VALUES(t,c,kpi,run_id,'2026-01-01','2026-12-31',125.50,actor);
 BEGIN
  UPDATE analytics_kpi_snapshots SET value=999 WHERE tenant_id=t AND company_id=c AND id=(SELECT id FROM analytics_kpi_snapshots WHERE tenant_id=t AND company_id=c AND kpi_id=kpi);
 EXCEPTION WHEN raise_exception THEN blocked:=true;
 END;
 IF NOT blocked THEN RAISE EXCEPTION 'KPI snapshot was mutable'; END IF;
 blocked:=false;
 BEGIN
  DELETE FROM analytics_kpi_snapshots WHERE tenant_id=t AND company_id=c AND kpi_id=kpi;
 EXCEPTION WHEN raise_exception THEN blocked:=true;
 END;
 IF NOT blocked THEN RAISE EXCEPTION 'KPI snapshot could be deleted'; END IF;
 INSERT INTO analytics_dashboards(id,tenant_id,company_id,dashboard_code,dashboard_name,owner_user_id,created_by)
 VALUES(dashboard,t,c,'FINANCE_OVERVIEW','Finance overview',actor,actor);
 INSERT INTO analytics_dashboard_versions(id,tenant_id,company_id,dashboard_id,version_number,layout_spec,widget_spec,created_by)
 VALUES(dashboard_version,t,c,dashboard,1,'{"columns":12}',jsonb_build_array(jsonb_build_object('type','report','reportId',report::text)),actor);
 UPDATE analytics_dashboard_versions SET status='PUBLISHED',published_by=actor,published_at=now() WHERE id=dashboard_version;
 UPDATE analytics_dashboards SET status='ACTIVE',current_version=1 WHERE id=dashboard;
 BEGIN
  UPDATE analytics_dashboard_versions SET widget_spec='[]' WHERE id=dashboard_version;
  RAISE EXCEPTION 'Published dashboard version mutation was accepted';
 EXCEPTION WHEN raise_exception THEN
  IF SQLERRM='Published dashboard version mutation was accepted' THEN RAISE; END IF;
 END;
 PERFORM set_config('app.test_analytics_kpi_tenant',t::text,true);
END $$;
SET LOCAL ROLE samaneh_runtime;
SELECT set_config('app.tenant_id','fddddddd-dddd-4ddd-8ddd-dddddddddddd',true);
DO $$
BEGIN
 IF EXISTS(SELECT 1 FROM analytics_kpi_definitions WHERE tenant_id=current_setting('app.test_analytics_kpi_tenant')::uuid)
  OR EXISTS(SELECT 1 FROM analytics_kpi_snapshots WHERE tenant_id=current_setting('app.test_analytics_kpi_tenant')::uuid)
  OR EXISTS(SELECT 1 FROM analytics_dashboards WHERE tenant_id=current_setting('app.test_analytics_kpi_tenant')::uuid)
  OR EXISTS(SELECT 1 FROM analytics_dashboard_versions WHERE tenant_id=current_setting('app.test_analytics_kpi_tenant')::uuid)
 THEN RAISE EXCEPTION 'KPI/dashboard tenant isolation leaked another tenant data'; END IF;
END $$;
RESET ROLE;
ROLLBACK;

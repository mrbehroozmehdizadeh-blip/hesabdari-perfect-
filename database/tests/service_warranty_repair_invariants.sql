-- Rollback-only warranty, repair work-order, parts and field-visit invariants.
BEGIN;
DO $service_test$
DECLARE
 t uuid:=gen_random_uuid(); c uuid:=gen_random_uuid(); actor uuid:=gen_random_uuid();
 partner uuid:=gen_random_uuid(); item uuid:=gen_random_uuid(); asset uuid:=gen_random_uuid();
 claim uuid:=gen_random_uuid(); work uuid:=gen_random_uuid(); task uuid:=gen_random_uuid();
 other_tenant uuid:=gen_random_uuid(); before_moves bigint; after_moves bigint;
BEGIN
 INSERT INTO tenants(id,tenant_code,display_name) VALUES(t,'SW-'||replace(t::text,'-',''),'Service warranty test');
 PERFORM set_config('app.tenant_id',t::text,true);
 INSERT INTO companies(id,tenant_id,company_code,legal_name,functional_currency)
 VALUES(c,t,'SW-TEST','Service warranty test company','IRR');
 INSERT INTO business_partners(id,tenant_id,company_id,partner_code,display_name,partner_type,created_by)
 VALUES(partner,t,c,'SW-CUSTOMER','Warranty customer','CUSTOMER',actor);
 INSERT INTO inventory_items(id,tenant_id,company_id,item_code,item_name,unit_code,created_by)
 VALUES(item,t,c,'SW-ITEM','Tracked equipment','EA',actor);
 INSERT INTO service_registered_assets(id,tenant_id,company_id,asset_tag,item_id,owner_partner_id,installed_at,
  warranty_starts_on,warranty_ends_on,registered_by)
 VALUES(asset,t,c,'SW-ASSET-1',item,partner,current_date-10,current_date-10,current_date+355,actor);
 INSERT INTO service_warranty_claims(id,tenant_id,company_id,claim_number,asset_id,failure_description,created_by)
 VALUES(claim,t,c,'SW-CLAIM-1',asset,'Equipment does not start',actor);
 INSERT INTO service_warranty_claim_history(tenant_id,company_id,claim_id,from_status,to_status,note,changed_by)
 VALUES(t,c,claim,NULL,'SUBMITTED','Claim registered',actor);
 INSERT INTO service_repair_work_orders(id,tenant_id,company_id,work_order_number,asset_id,partner_id,warranty_claim_id,
  priority,problem_summary,created_by)
 VALUES(work,t,c,'SW-WO-1',asset,partner,claim,'HIGH','Diagnose startup failure',actor);
 INSERT INTO service_work_order_history(tenant_id,company_id,work_order_id,from_status,to_status,note,changed_by)
 VALUES(t,c,work,NULL,'OPEN','Work order opened',actor);
 INSERT INTO service_work_order_tasks(id,tenant_id,company_id,work_order_id,task_number,description,created_by)
 VALUES(task,t,c,work,1,'Inspect power input',actor);
 INSERT INTO service_work_order_parts(tenant_id,company_id,work_order_id,item_id,quantity,usage_note,recorded_by)
 VALUES(t,c,work,item,1,'Replacement component reference only',actor);
 INSERT INTO service_field_visits(tenant_id,company_id,work_order_id,visit_number,planned_at,technician_id,created_by)
 VALUES(t,c,work,1,now()+interval '1 day',actor,actor);
 SELECT count(*) INTO before_moves FROM inventory_stock_movements WHERE tenant_id=t AND company_id=c AND item_id=item;
 UPDATE service_repair_work_orders SET status='ASSIGNED',assigned_to=actor WHERE tenant_id=t AND company_id=c AND id=work;
 INSERT INTO service_work_order_history(tenant_id,company_id,work_order_id,from_status,to_status,note,changed_by)
 VALUES(t,c,work,'OPEN','ASSIGNED','Technician assigned',actor);
 UPDATE service_repair_work_orders SET status='IN_PROGRESS' WHERE tenant_id=t AND company_id=c AND id=work;
 INSERT INTO service_work_order_history(tenant_id,company_id,work_order_id,from_status,to_status,note,changed_by)
 VALUES(t,c,work,'ASSIGNED','IN_PROGRESS','Diagnosis started',actor);
 UPDATE service_repair_work_orders SET status='COMPLETED',completed_at=now(),resolution_summary='Power module replaced'
 WHERE tenant_id=t AND company_id=c AND id=work;
 INSERT INTO service_work_order_history(tenant_id,company_id,work_order_id,from_status,to_status,note,changed_by)
 VALUES(t,c,work,'IN_PROGRESS','COMPLETED','Repair completed',actor);
 SELECT count(*) INTO after_moves FROM inventory_stock_movements WHERE tenant_id=t AND company_id=c AND item_id=item;
 IF before_moves<>after_moves THEN RAISE EXCEPTION 'Service parts registration must not post inventory movements'; END IF;
 IF (SELECT count(*) FROM service_work_order_history WHERE tenant_id=t AND company_id=c AND work_order_id=work)<>4 THEN
  RAISE EXCEPTION 'Work-order lifecycle history is incomplete';
 END IF;
 BEGIN
  UPDATE service_repair_work_orders SET status='OPEN',completed_at=NULL WHERE tenant_id=t AND company_id=c AND id=work;
  RAISE EXCEPTION 'Invalid completed-to-open transition was accepted';
 EXCEPTION WHEN raise_exception THEN
  IF SQLERRM='Invalid completed-to-open transition was accepted' THEN RAISE; END IF;
 END;
 PERFORM set_config('app.test_tenant_id',t::text,true);
END $service_test$;
SELECT set_config('app.tenant_id',gen_random_uuid()::text,true);
SET LOCAL ROLE samaneh_runtime;
DO $service_rls_test$
BEGIN
 IF EXISTS(SELECT 1 FROM service_registered_assets WHERE tenant_id=current_setting('app.test_tenant_id')::uuid)
   OR EXISTS(SELECT 1 FROM service_warranty_claims WHERE tenant_id=current_setting('app.test_tenant_id')::uuid)
   OR EXISTS(SELECT 1 FROM service_repair_work_orders WHERE tenant_id=current_setting('app.test_tenant_id')::uuid)
   OR EXISTS(SELECT 1 FROM service_work_order_history WHERE tenant_id=current_setting('app.test_tenant_id')::uuid)
   OR EXISTS(SELECT 1 FROM service_work_order_parts WHERE tenant_id=current_setting('app.test_tenant_id')::uuid)
 THEN RAISE EXCEPTION 'Service workflow tenant isolation leaked another tenant'; END IF;
END $service_rls_test$;
ROLLBACK;

-- Rollback-only supplier portal and collaboration invariants.
BEGIN;
DO $supplier_test$
DECLARE
 t uuid:=gen_random_uuid(); c uuid:=gen_random_uuid(); actor uuid:=gen_random_uuid();
 partner uuid:=gen_random_uuid(); member uuid:=gen_random_uuid(); request uuid:=gen_random_uuid();
 other_tenant uuid:=gen_random_uuid();
BEGIN
 INSERT INTO tenants(id,tenant_code,display_name) VALUES(t,'SUP-'||replace(t::text,'-',''),'Supplier portal test');
 PERFORM set_config('app.tenant_id',t::text,true);
 INSERT INTO companies(id,tenant_id,company_code,legal_name,functional_currency)
 VALUES(c,t,'SUP-TEST','Supplier portal test company','IRR');
 INSERT INTO business_partners(id,tenant_id,company_id,partner_code,display_name,partner_type,created_by)
 VALUES(partner,t,c,'SUP-001','Supplier partner','SUPPLIER',actor);
 INSERT INTO supplier_portal_memberships(id,tenant_id,company_id,partner_id,identity_issuer,identity_subject,email,display_name,invited_by)
 VALUES(member,t,c,partner,'https://id.example.test','supplier-subject-001','supplier@example.test','Supplier User',actor);
 UPDATE supplier_portal_memberships SET status='ACTIVE',activated_at=now() WHERE id=member;
 INSERT INTO supplier_collaboration_requests(id,tenant_id,company_id,supplier_partner_id,request_number,request_type,subject,description,created_by)
 VALUES(request,t,c,partner,'SUP-REQ-001','RFQ','Quote request','Please provide a quotation',actor);
 INSERT INTO supplier_collaboration_history(tenant_id,company_id,request_id,to_status,note,changed_by)
 VALUES(t,c,request,'OPEN','Request opened',actor);
 INSERT INTO supplier_collaboration_messages(tenant_id,company_id,request_id,sender_user_id,message_body)
 VALUES(t,c,request,actor,'Please submit lead time and pricing.');
 UPDATE supplier_collaboration_requests SET status='SUBMITTED',submitted_at=now() WHERE id=request;
 INSERT INTO supplier_collaboration_history(tenant_id,company_id,request_id,from_status,to_status,note,changed_by_membership_id)
 VALUES(t,c,request,'OPEN','SUBMITTED','Supplier submitted response',member);
 INSERT INTO supplier_collaboration_messages(tenant_id,company_id,request_id,sender_membership_id,message_body)
 VALUES(t,c,request,member,'Quotation response attached separately.');
 IF (SELECT count(*) FROM supplier_collaboration_messages WHERE tenant_id=t AND company_id=c AND request_id=request)<>2 THEN
  RAISE EXCEPTION 'Supplier collaboration thread did not preserve both parties messages';
 END IF;
 IF (SELECT count(*) FROM supplier_collaboration_history WHERE tenant_id=t AND company_id=c AND request_id=request)<>2 THEN
  RAISE EXCEPTION 'Supplier request history is incomplete';
 END IF;
 BEGIN
  UPDATE supplier_collaboration_messages SET message_body='edited' WHERE tenant_id=t AND company_id=c AND request_id=request;
  RAISE EXCEPTION 'Supplier message mutation was accepted';
 EXCEPTION WHEN raise_exception THEN
  IF SQLERRM='Supplier message mutation was accepted' THEN RAISE; END IF;
 END;
 PERFORM set_config('app.test_supplier_tenant',t::text,true);
END $supplier_test$;
SELECT set_config('app.tenant_id',gen_random_uuid()::text,true);
SET LOCAL ROLE samaneh_runtime;
DO $supplier_rls_test$
BEGIN
 IF EXISTS(SELECT 1 FROM supplier_portal_memberships WHERE tenant_id=current_setting('app.test_supplier_tenant')::uuid)
  OR EXISTS(SELECT 1 FROM supplier_collaboration_requests WHERE tenant_id=current_setting('app.test_supplier_tenant')::uuid)
  OR EXISTS(SELECT 1 FROM supplier_collaboration_messages WHERE tenant_id=current_setting('app.test_supplier_tenant')::uuid)
  OR EXISTS(SELECT 1 FROM supplier_collaboration_history WHERE tenant_id=current_setting('app.test_supplier_tenant')::uuid)
 THEN RAISE EXCEPTION 'Supplier collaboration tenant isolation leaked another tenant'; END IF;
END $supplier_rls_test$;
ROLLBACK;

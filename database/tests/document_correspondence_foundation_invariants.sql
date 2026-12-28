-- Rollback-only document registry, immutable version and correspondence workflow invariants.
BEGIN;
DO $$$
DECLARE
 t uuid:=gen_random_uuid(); c uuid:=gen_random_uuid(); actor uuid:=gen_random_uuid();
 partner uuid:=gen_random_uuid(); doc uuid:=gen_random_uuid(); ver uuid:=gen_random_uuid();
 corr uuid:=gen_random_uuid(); blocked boolean:=false;
BEGIN
 INSERT INTO tenants(id,tenant_code,display_name) VALUES(t,'DOC-'||replace(t::text,'-',''),'Document test');
 PERFORM set_config('app.tenant_id',t::text,true);
 INSERT INTO companies(id,tenant_id,company_code,legal_name,functional_currency)
 VALUES(c,t,'DOC-TEST','Document test company','IRR');
 INSERT INTO business_partners(id,tenant_id,company_id,partner_code,display_name,partner_type,created_by)
 VALUES(partner,t,c,'DOC-PARTNER','Correspondence counterparty','BOTH',actor);
 INSERT INTO business_documents(id,tenant_id,company_id,document_number,title,document_type,partner_id,created_by)
 VALUES(doc,t,c,'DOC-001','Signed agreement scan','CONTRACT',partner,actor);
 INSERT INTO business_document_versions(id,tenant_id,company_id,document_id,version_number,storage_key,original_file_name,mime_type,byte_size,sha256,uploaded_by)
 VALUES(ver,t,c,doc,1,'tenant-storage/key-001','agreement.pdf','application/pdf',1024,repeat('a',64),actor);
 BEGIN
  UPDATE business_document_versions SET original_file_name='tampered.pdf' WHERE tenant_id=t AND company_id=c AND id=ver;
 EXCEPTION WHEN raise_exception THEN blocked:=true;
 END;
 IF NOT blocked THEN RAISE EXCEPTION 'Document version metadata was mutable'; END IF;
 blocked:=false;
 BEGIN
  DELETE FROM business_document_versions WHERE tenant_id=t AND company_id=c AND id=ver;
 EXCEPTION WHEN raise_exception THEN blocked:=true;
 END;
 IF NOT blocked THEN RAISE EXCEPTION 'Document version could be deleted'; END IF;
 INSERT INTO business_correspondence(id,tenant_id,company_id,correspondence_number,direction,subject,sender_name,recipient_name,partner_id,received_or_sent_at,response_due_at,created_by)
 VALUES(corr,t,c,'COR-001','INBOUND','Request for clarification','Counterparty','Company',partner,now(),now()+interval '3 days',actor);
 INSERT INTO business_correspondence_history(tenant_id,company_id,correspondence_id,to_status,note,changed_by)
 VALUES(t,c,corr,'REGISTERED','ثبت اولیه نامه',actor);
 IF NOT EXISTS(SELECT 1 FROM business_documents WHERE tenant_id=t AND company_id=c AND id=doc)
    OR NOT EXISTS(SELECT 1 FROM business_document_versions WHERE tenant_id=t AND company_id=c AND id=ver)
    OR NOT EXISTS(SELECT 1 FROM business_correspondence WHERE tenant_id=t AND company_id=c AND id=corr)
    OR NOT EXISTS(SELECT 1 FROM business_correspondence_history WHERE tenant_id=t AND company_id=c AND correspondence_id=corr) THEN
  RAISE EXCEPTION 'Document or correspondence workflow records were not persisted';
 END IF;
 PERFORM set_config('app.test_document_tenant',t::text,true);
END $$;

SET LOCAL ROLE samaneh_runtime;
SELECT set_config('app.tenant_id','eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee',true);
DO $$
BEGIN
 IF EXISTS(SELECT 1 FROM business_documents WHERE tenant_id=current_setting('app.test_document_tenant')::uuid)
    OR EXISTS(SELECT 1 FROM business_document_versions WHERE tenant_id=current_setting('app.test_document_tenant')::uuid)
    OR EXISTS(SELECT 1 FROM business_correspondence WHERE tenant_id=current_setting('app.test_document_tenant')::uuid)
    OR EXISTS(SELECT 1 FROM business_correspondence_history WHERE tenant_id=current_setting('app.test_document_tenant')::uuid) THEN
  RAISE EXCEPTION 'Document or correspondence tenant isolation leaked data';
 END IF;
END $$;
RESET ROLE;
ROLLBACK;

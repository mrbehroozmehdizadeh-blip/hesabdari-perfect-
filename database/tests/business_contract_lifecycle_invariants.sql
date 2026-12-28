-- Rollback-only contract lifecycle, immutable approval and tenant isolation invariants.
BEGIN;
DO $$$
DECLARE
 t uuid:=gen_random_uuid(); c uuid:=gen_random_uuid(); actor uuid:=gen_random_uuid();
 partner uuid:=gen_random_uuid(); contract_id uuid:=gen_random_uuid(); version_id uuid:=gen_random_uuid();
 obligation_id uuid:=gen_random_uuid(); blocked boolean:=false;
BEGIN
 INSERT INTO tenants(id,tenant_code,display_name) VALUES(t,'CT-'||replace(t::text,'-',''),'Contract test');
 PERFORM set_config('app.tenant_id',t::text,true);
 INSERT INTO companies(id,tenant_id,company_code,legal_name,functional_currency)
 VALUES(c,t,'CT-TEST','Contract test company','IRR');
 INSERT INTO business_partners(id,tenant_id,company_id,partner_code,display_name,partner_type,created_by)
 VALUES(partner,t,c,'CT-PARTNER','Contract counterparty','BOTH',actor);
 INSERT INTO business_contracts(id,tenant_id,company_id,contract_number,title,partner_id,contract_type,status,start_date,end_date,currency_code,created_by)
 VALUES(contract_id,t,c,'CT-001','Test contract',partner,'SERVICE','DRAFT',CURRENT_DATE,CURRENT_DATE+365,'IRR',actor);
 INSERT INTO business_contract_versions(id,tenant_id,company_id,contract_id,version_number,terms,effective_from,status,created_by)
 VALUES(version_id,t,c,contract_id,1,'Initial contract terms',CURRENT_DATE,'DRAFT',actor);
 UPDATE business_contract_versions SET status='APPROVED',approved_by=actor,approved_at=now()
 WHERE tenant_id=t AND company_id=c AND id=version_id;
 BEGIN
  UPDATE business_contract_versions SET terms='tampered' WHERE tenant_id=t AND company_id=c AND id=version_id;
 EXCEPTION WHEN raise_exception THEN blocked:=true;
 END;
 IF NOT blocked THEN RAISE EXCEPTION 'Approved contract version was mutable'; END IF;
 INSERT INTO business_contract_obligations(id,tenant_id,company_id,contract_id,obligation_code,description,due_date,created_by)
 VALUES(obligation_id,t,c,contract_id,'DELIVERY-1','Deliver contracted service',CURRENT_DATE+30,actor);
 IF NOT EXISTS(SELECT 1 FROM business_contract_obligations WHERE tenant_id=t AND company_id=c AND id=obligation_id) THEN
  RAISE EXCEPTION 'Contract obligation was not persisted';
 END IF;
 PERFORM set_config('app.test_contract_tenant',t::text,true);
END $$;

-- Seed as owner; verify visibility under the restricted runtime role so FORCE RLS is exercised.
SET LOCAL ROLE samaneh_runtime;
SELECT set_config('app.tenant_id','eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee',true);
DO $$
BEGIN
 IF EXISTS(SELECT 1 FROM business_contracts WHERE tenant_id=current_setting('app.test_contract_tenant')::uuid)
    OR EXISTS(SELECT 1 FROM business_contract_versions WHERE tenant_id=current_setting('app.test_contract_tenant')::uuid)
    OR EXISTS(SELECT 1 FROM business_contract_obligations WHERE tenant_id=current_setting('app.test_contract_tenant')::uuid) THEN
  RAISE EXCEPTION 'Contract tenant isolation leaked another tenant data';
 END IF;
END $$;
RESET ROLE;
ROLLBACK;

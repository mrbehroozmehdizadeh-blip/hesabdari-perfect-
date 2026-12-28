-- Rollback-only CRM relationship, tenant isolation and source-master invariants.
BEGIN;
DO $$
DECLARE t text;
BEGIN
 FOREACH t IN ARRAY ARRAY['crm_pipeline_stages','crm_leads','crm_opportunities','crm_activities'] LOOP
  IF NOT EXISTS(SELECT 1 FROM pg_policies WHERE tablename=t AND policyname='tenant_isolation_'||t) THEN
   RAISE EXCEPTION 'Missing tenant policy for %',t;
  END IF;
  IF EXISTS(SELECT 1 FROM pg_class WHERE relname=t AND (NOT relrowsecurity OR NOT relforcerowsecurity)) THEN
   RAISE EXCEPTION 'Tenant RLS must be forced for %',t;
  END IF;
 END LOOP;
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='fk_crm_opp_currency') OR
    NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='fk_crm_lead_currency') THEN
  RAISE EXCEPTION 'CRM monetary values must reference company currencies';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='fk_crm_activity_opp') THEN
  RAISE EXCEPTION 'CRM activities must reference authoritative opportunities';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='fk_crm_stage_company' AND confdeltype='c') THEN
  RAISE EXCEPTION 'Company-owned CRM pipeline stages must cascade when an empty company is deleted';
 END IF;
END $$;

-- Seed as the migration/test owner, then test visibility using the real restricted runtime role.
DO $$
DECLARE
 t uuid:='cccccccc-cccc-4ccc-8ccc-cccccccccccc';
 c uuid:='cccccccc-cccc-4ccc-8ccc-cccccccc0001';
 actor uuid:='cccccccc-cccc-4ccc-8ccc-cccccccc0002';
 partner uuid:='cccccccc-cccc-4ccc-8ccc-cccccccc0003';
 lead uuid:='cccccccc-cccc-4ccc-8ccc-cccccccc0004';
 opportunity uuid:='cccccccc-cccc-4ccc-8ccc-cccccccc0005';
 activity uuid:='cccccccc-cccc-4ccc-8ccc-cccccccc0006';
 stage uuid;
BEGIN
 INSERT INTO tenants(id,tenant_code,display_name) VALUES(t,'CRM-RLS-TEST','CRM invariant test');
 PERFORM set_config('app.tenant_id',t::text,true);
 INSERT INTO companies(id,tenant_id,company_code,legal_name,functional_currency)
 VALUES(c,t,'CRM-RLS-TEST','CRM test company','IRR');
 INSERT INTO business_partners(id,tenant_id,company_id,partner_code,display_name,partner_type,created_by)
 VALUES(partner,t,c,'CRM-RLS-CUSTOMER','CRM test customer','CUSTOMER',actor);
 SELECT id INTO stage FROM crm_pipeline_stages
 WHERE tenant_id=t AND company_id=c AND stage_code='QUALIFIED';
 IF stage IS NULL THEN RAISE EXCEPTION 'Default CRM pipeline stages were not seeded'; END IF;
 INSERT INTO crm_leads(id,tenant_id,company_id,lead_code,title,source,status,stage_id,partner_id,estimated_value,currency_code,created_by)
 VALUES(lead,t,c,'CRM-RLS-LEAD','CRM test lead','OTHER','CONVERTED',stage,partner,100,'IRR',actor);
 INSERT INTO crm_opportunities(id,tenant_id,company_id,opportunity_code,title,partner_id,lead_id,stage_id,estimated_value,currency_code,created_by)
 VALUES(opportunity,t,c,'CRM-RLS-OPP','CRM test opportunity',partner,lead,stage,100,'IRR',actor);
 INSERT INTO crm_activities(id,tenant_id,company_id,activity_type,subject,partner_id,lead_id,opportunity_id,created_by)
 VALUES(activity,t,c,'CALL','CRM test call',partner,lead,opportunity,actor);
 IF (SELECT count(*) FROM crm_activities WHERE tenant_id=t AND company_id=c AND id=activity)<>1 THEN
  RAISE EXCEPTION 'CRM activity did not link to authoritative CRM records';
 END IF;
END $$;

SET LOCAL ROLE samaneh_runtime;
SELECT set_config('app.tenant_id','dddddddd-dddd-4ddd-8ddd-dddddddddddd',true);
DO $$
BEGIN
 IF EXISTS(SELECT 1 FROM crm_leads WHERE tenant_id='cccccccc-cccc-4ccc-8ccc-cccccccccccc') THEN
  RAISE EXCEPTION 'CRM tenant isolation leaked another tenant lead';
 END IF;
END $$;
RESET ROLE;
ROLLBACK;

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
END $$;

DO $$
DECLARE
 t uuid:=gen_random_uuid(); c uuid:=gen_random_uuid(); actor uuid:=gen_random_uuid();
 partner uuid:=gen_random_uuid(); lead uuid:=gen_random_uuid(); opportunity uuid:=gen_random_uuid();
 activity uuid:=gen_random_uuid(); stage uuid; other_tenant uuid:=gen_random_uuid();
BEGIN
 INSERT INTO tenants(id,tenant_code,display_name) VALUES(t,'CRM-'||replace(t::text,'-',''),'CRM invariant test');
 PERFORM set_config('app.tenant_id',t::text,true);
 INSERT INTO companies(id,tenant_id,company_code,legal_name,functional_currency)
 VALUES(c,t,'CRM-TEST','CRM test company','IRR');
 INSERT INTO business_partners(id,tenant_id,company_id,partner_code,display_name,partner_type,created_by)
 VALUES(partner,t,c,'CRM-CUSTOMER','CRM test customer','CUSTOMER',actor);
 SELECT id INTO stage FROM crm_pipeline_stages
 WHERE tenant_id=t AND company_id=c AND stage_code='QUALIFIED';
 IF stage IS NULL THEN RAISE EXCEPTION 'Default CRM pipeline stages were not seeded'; END IF;
 INSERT INTO crm_leads(id,tenant_id,company_id,lead_code,title,source,status,stage_id,partner_id,estimated_value,currency_code,created_by)
 VALUES(lead,t,c,'CRM-LEAD-1','CRM test lead','OTHER','CONVERTED',stage,partner,100,'IRR',actor);
 INSERT INTO crm_opportunities(id,tenant_id,company_id,opportunity_code,title,partner_id,lead_id,stage_id,estimated_value,currency_code,created_by)
 VALUES(opportunity,t,c,'CRM-OPP-1','CRM test opportunity',partner,lead,stage,100,'IRR',actor);
 INSERT INTO crm_activities(id,tenant_id,company_id,activity_type,subject,partner_id,lead_id,opportunity_id,created_by)
 VALUES(activity,t,c,'CALL','CRM test call',partner,lead,opportunity,actor);
 IF (SELECT count(*) FROM crm_activities WHERE tenant_id=t AND company_id=c AND id=activity)<>1 THEN
  RAISE EXCEPTION 'CRM activity did not link to authoritative CRM records';
 END IF;
 PERFORM set_config('app.tenant_id',other_tenant::text,true);
 IF EXISTS(SELECT 1 FROM crm_leads WHERE tenant_id=t) THEN
  RAISE EXCEPTION 'CRM tenant isolation leaked another tenant lead';
 END IF;
END $$;
ROLLBACK;

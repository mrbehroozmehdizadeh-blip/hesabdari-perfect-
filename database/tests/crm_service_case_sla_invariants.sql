-- Rollback-only service-case SLA, history and tenant isolation invariants.
BEGIN;
DO $$
BEGIN
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='fk_crm_sla_company' AND confdeltype='c') THEN
  RAISE EXCEPTION 'Company-owned CRM SLA policies must cascade when an empty company is deleted';
 END IF;
END $$;
DO $$
DECLARE
 t uuid:=gen_random_uuid(); c uuid:=gen_random_uuid(); actor uuid:=gen_random_uuid();
 partner uuid:=gen_random_uuid(); v_case_id uuid:=gen_random_uuid(); policy_id uuid;
 response_minutes integer; v_resolution_minutes integer; opened timestamptz:=now();
 response_due timestamptz; resolution_due timestamptz;
BEGIN
 INSERT INTO tenants(id,tenant_code,display_name) VALUES(t,'CS-'||replace(t::text,'-',''),'CRM service test');
 PERFORM set_config('app.tenant_id',t::text,true);
 INSERT INTO companies(id,tenant_id,company_code,legal_name,functional_currency)
 VALUES(c,t,'CS-TEST','CRM service test company','IRR');
 SELECT id,first_response_minutes,resolution_minutes INTO policy_id,response_minutes,v_resolution_minutes
 FROM crm_service_sla_policies WHERE tenant_id=t AND company_id=c AND priority='HIGH';
 IF policy_id IS NULL OR response_minutes<>120 OR v_resolution_minutes<>1440 THEN
  RAISE EXCEPTION 'Default HIGH SLA policy was not seeded correctly';
 END IF;
 INSERT INTO business_partners(id,tenant_id,company_id,partner_code,display_name,partner_type,created_by)
 VALUES(partner,t,c,'CS-CUSTOMER','Service test customer','CUSTOMER',actor);
 response_due:=opened+make_interval(mins=>response_minutes);
 resolution_due:=opened+make_interval(mins=>v_resolution_minutes);
 INSERT INTO crm_service_cases(id,tenant_id,company_id,case_number,partner_id,subject,priority,status,sla_policy_id,
  opened_at,first_response_due_at,resolution_due_at,created_by)
 VALUES(v_case_id,t,c,'CS-CASE-1',partner,'Service test case','HIGH','NEW',policy_id,opened,response_due,resolution_due,actor);
 INSERT INTO crm_service_case_history(tenant_id,company_id,case_id,from_status,to_status,note,changed_by)
 VALUES(t,c,v_case_id,NULL,'NEW','Created',actor);
 UPDATE crm_service_cases SET status='IN_PROGRESS',first_response_at=now(),updated_at=now()
 WHERE tenant_id=t AND company_id=c AND id=v_case_id;
 INSERT INTO crm_service_case_history(tenant_id,company_id,case_id,from_status,to_status,note,changed_by)
 VALUES(t,c,v_case_id,'NEW','IN_PROGRESS','Started work',actor);
 IF (SELECT count(*) FROM crm_service_case_history WHERE tenant_id=t AND company_id=c AND case_id=v_case_id)<>2 THEN
  RAISE EXCEPTION 'Service case status history was not persisted';
 END IF;
 PERFORM set_config('app.test_crm_service_tenant',t::text,true);
END $$;

-- The owner seeds the fixture; the actual isolation assertion runs as the restricted runtime role.
SET LOCAL ROLE samaneh_runtime;
SELECT set_config('app.tenant_id','eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee',true);
DO $$$
BEGIN
 IF EXISTS(SELECT 1 FROM crm_service_cases WHERE tenant_id=current_setting('app.test_crm_service_tenant')::uuid)
    OR EXISTS(SELECT 1 FROM crm_service_case_history WHERE tenant_id=current_setting('app.test_crm_service_tenant')::uuid) THEN
  RAISE EXCEPTION 'Service case tenant isolation leaked another tenant data';
 END IF;
END $$;
RESET ROLE;
ROLLBACK;

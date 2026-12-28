-- CRM SLA policies are company-owned configuration and should be removed with an otherwise empty company.
BEGIN;
ALTER TABLE crm_service_sla_policies DROP CONSTRAINT fk_crm_sla_company;
ALTER TABLE crm_service_sla_policies
 ADD CONSTRAINT fk_crm_sla_company FOREIGN KEY(tenant_id,company_id)
 REFERENCES companies(tenant_id,id) ON DELETE CASCADE;
COMMIT;

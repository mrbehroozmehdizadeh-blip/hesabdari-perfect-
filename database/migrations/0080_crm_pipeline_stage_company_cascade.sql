-- CRM pipeline stages are company-owned configuration and should be removed with an otherwise empty company.
BEGIN;
ALTER TABLE crm_pipeline_stages DROP CONSTRAINT fk_crm_stage_company;
ALTER TABLE crm_pipeline_stages
 ADD CONSTRAINT fk_crm_stage_company FOREIGN KEY(tenant_id,company_id)
 REFERENCES companies(tenant_id,id) ON DELETE CASCADE;
COMMIT;

-- Stage 7 batch 30: customer service cases, priority-based SLA targets and immutable status history.
BEGIN;

INSERT INTO authorization_permissions(permission_code,description) VALUES
 ('CRM_SERVICE_READ','مشاهده درخواست‌های خدمات و سوابق رسیدگی'),
 ('CRM_SERVICE_MANAGE','ایجاد و مدیریت درخواست‌های خدمات')
ON CONFLICT(permission_code) DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code)
SELECT 'FINANCE_ADMIN',permission_code FROM authorization_permissions
WHERE permission_code IN('CRM_SERVICE_READ','CRM_SERVICE_MANAGE') ON CONFLICT DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code) VALUES
 ('FINANCE_VIEWER','CRM_SERVICE_READ'),
 ('FINANCE_ACCOUNTANT','CRM_SERVICE_READ')
ON CONFLICT DO NOTHING;

CREATE TABLE crm_service_sla_policies(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL,
 policy_code varchar(30) NOT NULL, policy_name varchar(120) NOT NULL,
 priority varchar(10) NOT NULL,
 first_response_minutes integer NOT NULL,
 resolution_minutes integer NOT NULL,
 is_active boolean NOT NULL DEFAULT true,
 created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_crm_sla_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT uq_crm_sla_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_crm_sla_priority UNIQUE(tenant_id,company_id,priority),
 CONSTRAINT ck_crm_sla_priority CHECK(priority IN('LOW','NORMAL','HIGH','URGENT')),
 CONSTRAINT ck_crm_sla_response CHECK(first_response_minutes BETWEEN 1 AND 43200),
 CONSTRAINT ck_crm_sla_resolution CHECK(resolution_minutes>=first_response_minutes AND resolution_minutes<=129600)
);

INSERT INTO crm_service_sla_policies(tenant_id,company_id,policy_code,policy_name,priority,first_response_minutes,resolution_minutes)
SELECT c.tenant_id,c.id,v.code,v.name,v.priority,v.response,v.resolution
FROM companies c CROSS JOIN (VALUES
 ('SLA-LOW','خدمات عادی','LOW',1440,10080),
 ('SLA-NORMAL','خدمات استاندارد','NORMAL',480,4320),
 ('SLA-HIGH','خدمات با اولویت بالا','HIGH',120,1440),
 ('SLA-URGENT','خدمات فوری','URGENT',30,240)
) v(code,name,priority,response,resolution)
ON CONFLICT(tenant_id,company_id,priority) DO NOTHING;

CREATE OR REPLACE FUNCTION seed_crm_service_sla_policies()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 INSERT INTO crm_service_sla_policies(tenant_id,company_id,policy_code,policy_name,priority,first_response_minutes,resolution_minutes)
 VALUES
  (NEW.tenant_id,NEW.id,'SLA-LOW','خدمات عادی','LOW',1440,10080),
  (NEW.tenant_id,NEW.id,'SLA-NORMAL','خدمات استاندارد','NORMAL',480,4320),
  (NEW.tenant_id,NEW.id,'SLA-HIGH','خدمات با اولویت بالا','HIGH',120,1440),
  (NEW.tenant_id,NEW.id,'SLA-URGENT','خدمات فوری','URGENT',30,240)
 ON CONFLICT(tenant_id,company_id,priority) DO NOTHING;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_seed_crm_service_sla_policies
 AFTER INSERT ON companies FOR EACH ROW EXECUTE FUNCTION seed_crm_service_sla_policies();

CREATE TABLE crm_service_cases(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL,
 case_number varchar(40) NOT NULL,
 partner_id uuid NOT NULL,
 subject varchar(200) NOT NULL,
 description varchar(4000) NOT NULL DEFAULT '',
 category varchar(60) NOT NULL DEFAULT 'GENERAL',
 priority varchar(10) NOT NULL DEFAULT 'NORMAL',
 status varchar(20) NOT NULL DEFAULT 'NEW',
 source varchar(20) NOT NULL DEFAULT 'OTHER',
 sla_policy_id uuid NOT NULL,
 opened_at timestamptz NOT NULL DEFAULT now(),
 first_response_due_at timestamptz NOT NULL,
 resolution_due_at timestamptz NOT NULL,
 first_response_at timestamptz,
 resolved_at timestamptz,
 assigned_to uuid,
 created_by uuid NOT NULL,
 created_at timestamptz NOT NULL DEFAULT now(),
 updated_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_crm_case_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT fk_crm_case_partner FOREIGN KEY(tenant_id,company_id,partner_id) REFERENCES business_partners(tenant_id,company_id,id),
 CONSTRAINT fk_crm_case_sla FOREIGN KEY(tenant_id,company_id,sla_policy_id) REFERENCES crm_service_sla_policies(tenant_id,company_id,id),
 CONSTRAINT uq_crm_case_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_crm_case_number UNIQUE(tenant_id,company_id,case_number),
 CONSTRAINT ck_crm_case_priority CHECK(priority IN('LOW','NORMAL','HIGH','URGENT')),
 CONSTRAINT ck_crm_case_status CHECK(status IN('NEW','OPEN','IN_PROGRESS','WAITING_CUSTOMER','RESOLVED','CLOSED')),
 CONSTRAINT ck_crm_case_source CHECK(source IN('OTHER','PHONE','EMAIL','PORTAL','IN_PERSON','CRM')),
 CONSTRAINT ck_crm_case_subject CHECK(length(btrim(subject)) BETWEEN 1 AND 200),
 CONSTRAINT ck_crm_case_dates CHECK(first_response_due_at>=opened_at AND resolution_due_at>=first_response_due_at AND (resolved_at IS NULL OR resolved_at>=opened_at))
);
CREATE INDEX ix_crm_service_cases_queue ON crm_service_cases(tenant_id,company_id,status,priority,updated_at DESC);
CREATE INDEX ix_crm_service_cases_sla ON crm_service_cases(tenant_id,company_id,resolution_due_at) WHERE status NOT IN('RESOLVED','CLOSED');

CREATE TABLE crm_service_case_history(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL, case_id uuid NOT NULL,
 from_status varchar(20), to_status varchar(20) NOT NULL,
 note varchar(2000) NOT NULL DEFAULT '',
 changed_by uuid NOT NULL,
 changed_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_crm_case_history_case FOREIGN KEY(tenant_id,company_id,case_id) REFERENCES crm_service_cases(tenant_id,company_id,id),
 CONSTRAINT ck_crm_case_history_to CHECK(to_status IN('NEW','OPEN','IN_PROGRESS','WAITING_CUSTOMER','RESOLVED','CLOSED')),
 CONSTRAINT ck_crm_case_history_from CHECK(from_status IS NULL OR from_status IN('NEW','OPEN','IN_PROGRESS','WAITING_CUSTOMER','RESOLVED','CLOSED'))
);
CREATE INDEX ix_crm_case_history_case ON crm_service_case_history(tenant_id,company_id,case_id,changed_at DESC);

DO $$
DECLARE t text;
BEGIN
 FOREACH t IN ARRAY ARRAY['crm_service_sla_policies','crm_service_cases','crm_service_case_history'] LOOP
  EXECUTE format('ALTER TABLE %I ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('ALTER TABLE %I FORCE ROW LEVEL SECURITY',t);
  EXECUTE format('CREATE POLICY %I ON %I USING(tenant_id=nullif(current_setting(''app.tenant_id'',true),'''')::uuid) WITH CHECK(tenant_id=nullif(current_setting(''app.tenant_id'',true),'''')::uuid)','tenant_isolation_'||t,t);
 END LOOP;
END $$;
GRANT SELECT,INSERT,UPDATE,DELETE ON TABLE crm_service_sla_policies TO samaneh_runtime;
GRANT SELECT,INSERT,UPDATE ON TABLE crm_service_cases TO samaneh_runtime;
GRANT SELECT,INSERT ON TABLE crm_service_case_history TO samaneh_runtime;

COMMIT;

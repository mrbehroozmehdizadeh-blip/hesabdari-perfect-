-- Stage 7 batch 29: CRM relationships reuse business_partners as the sole counterparty master.
BEGIN;

INSERT INTO authorization_permissions(permission_code,description) VALUES
 ('CRM_READ','مشاهده سرنخ‌ها، فرصت‌ها و فعالیت‌های ارتباط با مشتری'),
 ('CRM_MANAGE','مدیریت سرنخ‌ها، فرصت‌ها و فعالیت‌های ارتباط با مشتری')
ON CONFLICT(permission_code) DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code)
SELECT 'FINANCE_ADMIN',permission_code FROM authorization_permissions
WHERE permission_code IN ('CRM_READ','CRM_MANAGE') ON CONFLICT DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code) VALUES
 ('FINANCE_VIEWER','CRM_READ'),
 ('FINANCE_ACCOUNTANT','CRM_READ'),
 ('FINANCE_ACCOUNTANT','CRM_MANAGE')
ON CONFLICT DO NOTHING;

CREATE TABLE crm_pipeline_stages(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL,
 stage_code varchar(30) NOT NULL, stage_name varchar(100) NOT NULL,
 sort_order smallint NOT NULL, probability smallint NOT NULL DEFAULT 0,
 is_won boolean NOT NULL DEFAULT false, is_lost boolean NOT NULL DEFAULT false,
 is_active boolean NOT NULL DEFAULT true, created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_crm_stage_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT uq_crm_stage_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_crm_stage_code UNIQUE(tenant_id,company_id,stage_code),
 CONSTRAINT ck_crm_stage_probability CHECK(probability BETWEEN 0 AND 100),
 CONSTRAINT ck_crm_stage_terminal CHECK(NOT(is_won AND is_lost))
);

INSERT INTO crm_pipeline_stages(tenant_id,company_id,stage_code,stage_name,sort_order,probability,is_won,is_lost)
SELECT c.tenant_id,c.id,v.code,v.name,v.sort_order,v.probability,v.won,v.lost
FROM companies c
CROSS JOIN (VALUES
 ('NEW','جدید',1,5,false,false),
 ('QUALIFIED','واجد شرایط',2,20,false,false),
 ('PROPOSAL','پیشنهاد',3,50,false,false),
 ('NEGOTIATION','مذاکره',4,75,false,false),
 ('WON','موفق',5,100,true,false),
 ('LOST','ناموفق',6,0,false,true)
) v(code,name,sort_order,probability,won,lost)
ON CONFLICT(tenant_id,company_id,stage_code) DO NOTHING;

CREATE OR REPLACE FUNCTION seed_crm_pipeline_stages()
RETURNS trigger LANGUAGE plpgsql AS $function$
BEGIN
 INSERT INTO crm_pipeline_stages(tenant_id,company_id,stage_code,stage_name,sort_order,probability,is_won,is_lost)
 VALUES
  (NEW.tenant_id,NEW.id,'NEW','جدید',1,5,false,false),
  (NEW.tenant_id,NEW.id,'QUALIFIED','واجد شرایط',2,20,false,false),
  (NEW.tenant_id,NEW.id,'PROPOSAL','پیشنهاد',3,50,false,false),
  (NEW.tenant_id,NEW.id,'NEGOTIATION','مذاکره',4,75,false,false),
  (NEW.tenant_id,NEW.id,'WON','موفق',5,100,true,false),
  (NEW.tenant_id,NEW.id,'LOST','ناموفق',6,0,false,true)
 ON CONFLICT(tenant_id,company_id,stage_code) DO NOTHING;
 RETURN NEW;
END;
$function$;
CREATE TRIGGER trg_seed_crm_pipeline_stages
 AFTER INSERT ON companies FOR EACH ROW EXECUTE FUNCTION seed_crm_pipeline_stages();

CREATE TABLE crm_leads(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL,
 lead_code varchar(40) NOT NULL, title varchar(200) NOT NULL,
 organization_name varchar(200), contact_name varchar(160),
 email varchar(254), phone varchar(40), source varchar(60) NOT NULL DEFAULT 'OTHER',
 status varchar(16) NOT NULL DEFAULT 'NEW',
 stage_id uuid NOT NULL, partner_id uuid,
 estimated_value numeric(28,8), currency_code varchar(3),
 assigned_to uuid, notes varchar(2000) NOT NULL DEFAULT '',
 created_by uuid NOT NULL, created_at timestamptz NOT NULL DEFAULT now(), updated_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_crm_lead_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT fk_crm_lead_stage FOREIGN KEY(tenant_id,company_id,stage_id) REFERENCES crm_pipeline_stages(tenant_id,company_id,id),
 CONSTRAINT fk_crm_lead_partner FOREIGN KEY(tenant_id,company_id,partner_id) REFERENCES business_partners(tenant_id,company_id,id),
 CONSTRAINT fk_crm_lead_currency FOREIGN KEY(tenant_id,company_id,currency_code) REFERENCES company_currencies(tenant_id,company_id,currency_code),
 CONSTRAINT uq_crm_lead_code UNIQUE(tenant_id,company_id,lead_code),
 CONSTRAINT uq_crm_lead_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT ck_crm_lead_status CHECK(status IN('NEW','QUALIFIED','CONVERTED','DISQUALIFIED')),
 CONSTRAINT ck_crm_lead_value CHECK(estimated_value IS NULL OR estimated_value>=0),
 CONSTRAINT ck_crm_lead_currency CHECK(currency_code IS NULL OR currency_code ~ '^[A-Z]{3}$'),
 CONSTRAINT ck_crm_lead_email CHECK(email IS NULL OR (position('@' in email)>1 AND position('.' in split_part(email,'@',2))>1)),
 CONSTRAINT ck_crm_lead_title CHECK(length(btrim(title)) BETWEEN 1 AND 200)
);
CREATE INDEX ix_crm_leads_pipeline ON crm_leads(tenant_id,company_id,status,stage_id,updated_at DESC);

CREATE TABLE crm_opportunities(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL,
 opportunity_code varchar(40) NOT NULL, title varchar(200) NOT NULL,
 partner_id uuid NOT NULL, lead_id uuid, stage_id uuid NOT NULL,
 estimated_value numeric(28,8) NOT NULL DEFAULT 0, currency_code varchar(3) NOT NULL,
 expected_close_date date, owner_id uuid, notes varchar(2000) NOT NULL DEFAULT '',
 created_by uuid NOT NULL, created_at timestamptz NOT NULL DEFAULT now(), updated_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_crm_opp_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT fk_crm_opp_partner FOREIGN KEY(tenant_id,company_id,partner_id) REFERENCES business_partners(tenant_id,company_id,id),
 CONSTRAINT fk_crm_opp_lead FOREIGN KEY(tenant_id,company_id,lead_id) REFERENCES crm_leads(tenant_id,company_id,id),
 CONSTRAINT fk_crm_opp_stage FOREIGN KEY(tenant_id,company_id,stage_id) REFERENCES crm_pipeline_stages(tenant_id,company_id,id),
 CONSTRAINT fk_crm_opp_currency FOREIGN KEY(tenant_id,company_id,currency_code) REFERENCES company_currencies(tenant_id,company_id,currency_code),
 CONSTRAINT uq_crm_opp_code UNIQUE(tenant_id,company_id,opportunity_code),
 CONSTRAINT uq_crm_opp_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT ck_crm_opp_value CHECK(estimated_value>=0),
 CONSTRAINT ck_crm_opp_currency CHECK(currency_code ~ '^[A-Z]{3}$'),
 CONSTRAINT ck_crm_opp_title CHECK(length(btrim(title)) BETWEEN 1 AND 200)
);
CREATE INDEX ix_crm_opportunities_pipeline ON crm_opportunities(tenant_id,company_id,stage_id,expected_close_date);

CREATE TABLE crm_activities(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL,
 activity_type varchar(16) NOT NULL, subject varchar(200) NOT NULL,
 description varchar(2000) NOT NULL DEFAULT '', due_at timestamptz,
 completed_at timestamptz, partner_id uuid, lead_id uuid, opportunity_id uuid,
 assigned_to uuid, created_by uuid NOT NULL, created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_crm_activity_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT fk_crm_activity_partner FOREIGN KEY(tenant_id,company_id,partner_id) REFERENCES business_partners(tenant_id,company_id,id),
 CONSTRAINT fk_crm_activity_lead FOREIGN KEY(tenant_id,company_id,lead_id) REFERENCES crm_leads(tenant_id,company_id,id),
 CONSTRAINT fk_crm_activity_opp FOREIGN KEY(tenant_id,company_id,opportunity_id) REFERENCES crm_opportunities(tenant_id,company_id,id),
 CONSTRAINT ck_crm_activity_type CHECK(activity_type IN('CALL','EMAIL','MEETING','TASK','NOTE')),
 CONSTRAINT ck_crm_activity_link CHECK(num_nonnulls(partner_id,lead_id,opportunity_id)>=1),
 CONSTRAINT ck_crm_activity_subject CHECK(length(btrim(subject)) BETWEEN 1 AND 200)
);
CREATE INDEX ix_crm_activities_due ON crm_activities(tenant_id,company_id,due_at,completed_at);

DO $$
DECLARE t text;
BEGIN
 FOREACH t IN ARRAY ARRAY['crm_pipeline_stages','crm_leads','crm_opportunities','crm_activities'] LOOP
  EXECUTE format('ALTER TABLE %I ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('ALTER TABLE %I FORCE ROW LEVEL SECURITY',t);
  EXECUTE format('CREATE POLICY %I ON %I USING(tenant_id=nullif(current_setting(''app.tenant_id'',true),'''')::uuid) WITH CHECK(tenant_id=nullif(current_setting(''app.tenant_id'',true),'''')::uuid)','tenant_isolation_'||t,t);
 END LOOP;
END $$;
GRANT SELECT,INSERT,UPDATE,DELETE ON TABLE crm_pipeline_stages,crm_leads,crm_opportunities,crm_activities TO samaneh_runtime;
COMMIT;

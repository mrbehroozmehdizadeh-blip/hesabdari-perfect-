-- Stage 7 batch 31: contract lifecycle, immutable approved versions and obligations.
BEGIN;

INSERT INTO authorization_permissions(permission_code,description) VALUES
 ('CONTRACT_READ','مشاهده قراردادها، نسخه‌ها و تعهدات'),
 ('CONTRACT_MANAGE','ایجاد و مدیریت چرخه عمر قراردادها')
ON CONFLICT(permission_code) DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code)
SELECT 'FINANCE_ADMIN',permission_code FROM authorization_permissions
WHERE permission_code IN('CONTRACT_READ','CONTRACT_MANAGE') ON CONFLICT DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code) VALUES
 ('FINANCE_VIEWER','CONTRACT_READ'),
 ('FINANCE_ACCOUNTANT','CONTRACT_READ'),
 ('FINANCE_ACCOUNTANT','CONTRACT_MANAGE')
ON CONFLICT DO NOTHING;

CREATE TABLE business_contracts(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL,
 contract_number varchar(50) NOT NULL,
 title varchar(200) NOT NULL,
 partner_id uuid NOT NULL,
 contract_type varchar(30) NOT NULL DEFAULT 'GENERAL',
 status varchar(20) NOT NULL DEFAULT 'DRAFT',
 start_date date, end_date date,
 currency_code varchar(3),
 owner_id uuid,
 created_by uuid NOT NULL,
 created_at timestamptz NOT NULL DEFAULT now(),
 updated_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_business_contracts_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT fk_business_contracts_partner FOREIGN KEY(tenant_id,company_id,partner_id) REFERENCES business_partners(tenant_id,company_id,id),
 CONSTRAINT fk_business_contracts_currency FOREIGN KEY(tenant_id,company_id,currency_code) REFERENCES company_currencies(tenant_id,company_id,currency_code),
 CONSTRAINT uq_business_contracts_tenant_company_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_business_contracts_number UNIQUE(tenant_id,company_id,contract_number),
 CONSTRAINT ck_business_contracts_type CHECK(contract_type IN('GENERAL','SALES','PURCHASE','SERVICE','EMPLOYMENT','LEASE','PROJECT','NDA','OTHER')),
 CONSTRAINT ck_business_contracts_status CHECK(status IN('DRAFT','ACTIVE','SUSPENDED','EXPIRED','TERMINATED')),
 CONSTRAINT ck_business_contracts_dates CHECK(end_date IS NULL OR start_date IS NULL OR end_date>=start_date),
 CONSTRAINT ck_business_contracts_title CHECK(length(btrim(title)) BETWEEN 1 AND 200),
 CONSTRAINT ck_business_contracts_number CHECK(length(btrim(contract_number)) BETWEEN 1 AND 50)
);
CREATE INDEX ix_business_contracts_partner ON business_contracts(tenant_id,company_id,partner_id,status);
CREATE INDEX ix_business_contracts_expiry ON business_contracts(tenant_id,company_id,end_date) WHERE status IN('ACTIVE','SUSPENDED');

CREATE TABLE business_contract_versions(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL, contract_id uuid NOT NULL,
 version_number integer NOT NULL,
 terms text NOT NULL,
 effective_from date,
 effective_to date,
 status varchar(16) NOT NULL DEFAULT 'DRAFT',
 approved_by uuid,
 approved_at timestamptz,
 created_by uuid NOT NULL,
 created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_business_contract_versions_contract FOREIGN KEY(tenant_id,company_id,contract_id) REFERENCES business_contracts(tenant_id,company_id,id),
 CONSTRAINT uq_business_contract_versions_number UNIQUE(tenant_id,company_id,contract_id,version_number),
 CONSTRAINT uq_business_contract_versions_number_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT ck_business_contract_versions_number CHECK(version_number>0),
 CONSTRAINT ck_business_contract_versions_status CHECK(status IN('DRAFT','APPROVED','SUPERSEDED')),
 CONSTRAINT ck_business_contract_versions_dates CHECK(effective_to IS NULL OR effective_from IS NULL OR effective_to>=effective_from),
 CONSTRAINT ck_business_contract_versions_approval CHECK((status='DRAFT' AND approved_by IS NULL AND approved_at IS NULL) OR (status IN('APPROVED','SUPERSEDED') AND approved_by IS NOT NULL AND approved_at IS NOT NULL)),
 CONSTRAINT ck_business_contract_versions_terms CHECK(length(btrim(terms))>0)
);
CREATE INDEX ix_contract_versions_current ON business_contract_versions(tenant_id,company_id,contract_id,version_number DESC);

CREATE OR REPLACE FUNCTION protect_approved_contract_version()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP='DELETE' THEN
  IF OLD.status<>'DRAFT' THEN RAISE EXCEPTION 'Approved or superseded contract versions are immutable'; END IF;
  RETURN OLD;
 END IF;
 IF OLD.status<>'DRAFT' THEN RAISE EXCEPTION 'Approved or superseded contract versions are immutable'; END IF;
 IF NEW.tenant_id<>OLD.tenant_id OR NEW.company_id<>OLD.company_id OR NEW.contract_id<>OLD.contract_id
    OR NEW.version_number<>OLD.version_number OR NEW.created_by<>OLD.created_by OR NEW.created_at<>OLD.created_at THEN
  RAISE EXCEPTION 'Contract version identity fields are immutable';
 END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_protect_approved_contract_version
 BEFORE UPDATE OR DELETE ON business_contract_versions
 FOR EACH ROW EXECUTE FUNCTION protect_approved_contract_version();

CREATE TABLE business_contract_obligations(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL, contract_id uuid NOT NULL,
 obligation_code varchar(40) NOT NULL,
 description varchar(500) NOT NULL,
 due_date date NOT NULL,
 status varchar(16) NOT NULL DEFAULT 'OPEN',
 responsible_partner_id uuid,
 completed_at timestamptz,
 created_by uuid NOT NULL,
 created_at timestamptz NOT NULL DEFAULT now(),
 updated_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_business_contract_obligations_contract FOREIGN KEY(tenant_id,company_id,contract_id) REFERENCES business_contracts(tenant_id,company_id,id),
 CONSTRAINT fk_business_contract_obligations_partner FOREIGN KEY(tenant_id,company_id,responsible_partner_id) REFERENCES business_partners(tenant_id,company_id,id),
 CONSTRAINT uq_business_contract_obligations_code UNIQUE(tenant_id,company_id,contract_id,obligation_code),
 CONSTRAINT ck_business_contract_obligations_status CHECK(status IN('OPEN','IN_PROGRESS','COMPLETED','WAIVED','OVERDUE')),
 CONSTRAINT ck_business_contract_obligations_description CHECK(length(btrim(description)) BETWEEN 1 AND 500),
 CONSTRAINT ck_business_contract_obligations_completion CHECK((status='COMPLETED' AND completed_at IS NOT NULL) OR (status<>'COMPLETED' AND completed_at IS NULL))
);
CREATE INDEX ix_contract_obligations_due ON business_contract_obligations(tenant_id,company_id,due_date,status);

DO $$
DECLARE t text;
BEGIN
 FOREACH t IN ARRAY ARRAY['business_contracts','business_contract_versions','business_contract_obligations'] LOOP
  EXECUTE format('ALTER TABLE %I ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('ALTER TABLE %I FORCE ROW LEVEL SECURITY',t);
  EXECUTE format('CREATE POLICY %I ON %I USING(tenant_id=nullif(current_setting(''app.tenant_id'',true),'''')::uuid) WITH CHECK(tenant_id=nullif(current_setting(''app.tenant_id'',true),'''')::uuid)','tenant_isolation_'||t,t);
 END LOOP;
END $$;
GRANT SELECT,INSERT,UPDATE,DELETE ON TABLE business_contracts,business_contract_versions,business_contract_obligations TO samaneh_runtime;
COMMIT;

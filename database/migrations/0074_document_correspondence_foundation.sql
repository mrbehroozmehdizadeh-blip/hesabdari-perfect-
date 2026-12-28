-- Stage 7 batch 32: tenant-isolated document registry and correspondence tracking.
BEGIN;

INSERT INTO authorization_permissions(permission_code,description) VALUES
 ('DOC_READ','مشاهده اسناد و نسخه‌های ثبت‌شده'),
 ('DOC_MANAGE','ثبت و مدیریت فراداده اسناد'),
 ('CORRESPONDENCE_READ','مشاهده مکاتبات و پیگیری‌ها'),
 ('CORRESPONDENCE_MANAGE','ثبت و مدیریت مکاتبات')
ON CONFLICT(permission_code) DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code)
SELECT 'FINANCE_ADMIN',permission_code FROM authorization_permissions
WHERE permission_code IN('DOC_READ','DOC_MANAGE','CORRESPONDENCE_READ','CORRESPONDENCE_MANAGE')
ON CONFLICT DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code) VALUES
 ('FINANCE_VIEWER','DOC_READ'),('FINANCE_VIEWER','CORRESPONDENCE_READ'),
 ('FINANCE_ACCOUNTANT','DOC_READ'),('FINANCE_ACCOUNTANT','DOC_MANAGE'),
 ('FINANCE_ACCOUNTANT','CORRESPONDENCE_READ'),('FINANCE_ACCOUNTANT','CORRESPONDENCE_MANAGE')
ON CONFLICT DO NOTHING;

CREATE TABLE business_documents(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL,
 document_number varchar(50) NOT NULL,
 title varchar(250) NOT NULL,
 document_type varchar(24) NOT NULL DEFAULT 'GENERAL',
 confidentiality varchar(16) NOT NULL DEFAULT 'INTERNAL',
 status varchar(16) NOT NULL DEFAULT 'ACTIVE',
 partner_id uuid,
 contract_id uuid,
 service_case_id uuid,
 created_by uuid NOT NULL,
 created_at timestamptz NOT NULL DEFAULT now(),
 updated_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_business_documents_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT fk_business_documents_partner FOREIGN KEY(tenant_id,company_id,partner_id) REFERENCES business_partners(tenant_id,company_id,id),
 CONSTRAINT fk_business_documents_contract FOREIGN KEY(tenant_id,company_id,contract_id) REFERENCES business_contracts(tenant_id,company_id,id),
 CONSTRAINT fk_business_documents_service_case FOREIGN KEY(tenant_id,company_id,service_case_id) REFERENCES crm_service_cases(tenant_id,company_id,id),
 CONSTRAINT uq_business_documents_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_business_documents_number UNIQUE(tenant_id,company_id,document_number),
 CONSTRAINT ck_business_documents_type CHECK(document_type IN('GENERAL','CONTRACT','INVOICE','CORRESPONDENCE','TECHNICAL','HR','LEGAL','FINANCIAL','PROJECT','OTHER')),
 CONSTRAINT ck_business_documents_confidentiality CHECK(confidentiality IN('PUBLIC','INTERNAL','CONFIDENTIAL','RESTRICTED')),
 CONSTRAINT ck_business_documents_status CHECK(status IN('ACTIVE','ARCHIVED')),
 CONSTRAINT ck_business_documents_title CHECK(length(btrim(title)) BETWEEN 1 AND 250)
);
CREATE INDEX ix_business_documents_type ON business_documents(tenant_id,company_id,document_type,status,updated_at DESC);
CREATE INDEX ix_business_documents_partner ON business_documents(tenant_id,company_id,partner_id) WHERE partner_id IS NOT NULL;
CREATE INDEX ix_business_documents_contract ON business_documents(tenant_id,company_id,contract_id) WHERE contract_id IS NOT NULL;

CREATE TABLE business_document_versions(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL, document_id uuid NOT NULL,
 version_number integer NOT NULL,
 storage_key varchar(500) NOT NULL,
 original_file_name varchar(255) NOT NULL,
 mime_type varchar(120) NOT NULL,
 byte_size bigint NOT NULL,
 sha256 char(64) NOT NULL,
 uploaded_by uuid NOT NULL,
 uploaded_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_business_document_versions_document FOREIGN KEY(tenant_id,company_id,document_id) REFERENCES business_documents(tenant_id,company_id,id),
 CONSTRAINT uq_business_document_versions_number UNIQUE(tenant_id,company_id,document_id,version_number),
 CONSTRAINT uq_business_document_versions_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT ck_business_document_versions_number CHECK(version_number>0),
 CONSTRAINT ck_business_document_versions_key CHECK(length(btrim(storage_key)) BETWEEN 1 AND 500),
 CONSTRAINT ck_business_document_versions_name CHECK(length(btrim(original_file_name)) BETWEEN 1 AND 255),
 CONSTRAINT ck_business_document_versions_mime CHECK(length(btrim(mime_type)) BETWEEN 3 AND 120),
 CONSTRAINT ck_business_document_versions_size CHECK(byte_size BETWEEN 1 AND 1073741824),
 CONSTRAINT ck_business_document_versions_sha CHECK(sha256 ~ '^[0-9a-fA-F]{64}$')
);
CREATE INDEX ix_business_document_versions_latest ON business_document_versions(tenant_id,company_id,document_id,version_number DESC);

CREATE OR REPLACE FUNCTION prevent_business_document_version_mutation()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 RAISE EXCEPTION 'Document versions are immutable; register a new version instead';
END $$;
CREATE TRIGGER trg_business_document_versions_immutable
 BEFORE UPDATE OR DELETE ON business_document_versions
 FOR EACH ROW EXECUTE FUNCTION prevent_business_document_version_mutation();

CREATE TABLE business_correspondence(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL,
 correspondence_number varchar(50) NOT NULL,
 direction varchar(10) NOT NULL,
 subject varchar(250) NOT NULL,
 sender_name varchar(200) NOT NULL,
 recipient_name varchar(200) NOT NULL,
 partner_id uuid,
 contract_id uuid,
 service_case_id uuid,
 document_id uuid,
 received_or_sent_at timestamptz NOT NULL,
 response_due_at timestamptz,
 responded_at timestamptz,
 status varchar(20) NOT NULL DEFAULT 'REGISTERED',
 assigned_to uuid,
 summary varchar(3000) NOT NULL DEFAULT '',
 created_by uuid NOT NULL,
 created_at timestamptz NOT NULL DEFAULT now(),
 updated_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_business_correspondence_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT fk_business_correspondence_partner FOREIGN KEY(tenant_id,company_id,partner_id) REFERENCES business_partners(tenant_id,company_id,id),
 CONSTRAINT fk_business_correspondence_contract FOREIGN KEY(tenant_id,company_id,contract_id) REFERENCES business_contracts(tenant_id,company_id,id),
 CONSTRAINT fk_business_correspondence_case FOREIGN KEY(tenant_id,company_id,service_case_id) REFERENCES crm_service_cases(tenant_id,company_id,id),
 CONSTRAINT fk_business_correspondence_document FOREIGN KEY(tenant_id,company_id,document_id) REFERENCES business_documents(tenant_id,company_id,id),
 CONSTRAINT uq_business_correspondence_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_business_correspondence_number UNIQUE(tenant_id,company_id,correspondence_number),
 CONSTRAINT ck_business_correspondence_direction CHECK(direction IN('INBOUND','OUTBOUND')),
 CONSTRAINT ck_business_correspondence_status CHECK(status IN('REGISTERED','ASSIGNED','IN_PROGRESS','RESPONDED','CLOSED','CANCELLED')),
 CONSTRAINT ck_business_correspondence_subject CHECK(length(btrim(subject)) BETWEEN 1 AND 250),
 CONSTRAINT ck_business_correspondence_sender CHECK(length(btrim(sender_name)) BETWEEN 1 AND 200),
 CONSTRAINT ck_business_correspondence_recipient CHECK(length(btrim(recipient_name)) BETWEEN 1 AND 200),
 CONSTRAINT ck_business_correspondence_summary CHECK(length(summary)<=3000),
 CONSTRAINT ck_business_correspondence_dates CHECK(response_due_at IS NULL OR response_due_at>=received_or_sent_at),
 CONSTRAINT ck_business_correspondence_response CHECK((status IN('RESPONDED','CLOSED') AND responded_at IS NOT NULL) OR (status NOT IN('RESPONDED','CLOSED') AND responded_at IS NULL))
);
CREATE INDEX ix_business_correspondence_inbox ON business_correspondence(tenant_id,company_id,direction,status,received_or_sent_at DESC);
CREATE INDEX ix_business_correspondence_due ON business_correspondence(tenant_id,company_id,response_due_at) WHERE status IN('REGISTERED','ASSIGNED','IN_PROGRESS');
CREATE INDEX ix_business_correspondence_partner ON business_correspondence(tenant_id,company_id,partner_id) WHERE partner_id IS NOT NULL;

CREATE TABLE business_correspondence_history(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL, correspondence_id uuid NOT NULL,
 from_status varchar(20),
 to_status varchar(20) NOT NULL,
 note varchar(2000) NOT NULL DEFAULT '',
 changed_by uuid NOT NULL,
 changed_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_business_correspondence_history_parent FOREIGN KEY(tenant_id,company_id,correspondence_id) REFERENCES business_correspondence(tenant_id,company_id,id),
 CONSTRAINT ck_business_correspondence_history_to CHECK(to_status IN('REGISTERED','ASSIGNED','IN_PROGRESS','RESPONDED','CLOSED','CANCELLED')),
 CONSTRAINT ck_business_correspondence_history_from CHECK(from_status IS NULL OR from_status IN('REGISTERED','ASSIGNED','IN_PROGRESS','RESPONDED','CLOSED','CANCELLED'))
);
CREATE INDEX ix_business_correspondence_history_parent ON business_correspondence_history(tenant_id,company_id,correspondence_id,changed_at DESC);

DO $$
DECLARE t text;
BEGIN
 FOREACH t IN ARRAY ARRAY['business_documents','business_document_versions','business_correspondence','business_correspondence_history'] LOOP
  EXECUTE format('ALTER TABLE %I ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('ALTER TABLE %I FORCE ROW LEVEL SECURITY',t);
  EXECUTE format('CREATE POLICY %I ON %I USING(tenant_id=nullif(current_setting(''app.tenant_id'',true),'''')::uuid) WITH CHECK(tenant_id=nullif(current_setting(''app.tenant_id'',true),'''')::uuid)','tenant_isolation_'||t,t);
 END LOOP;
END $$;
GRANT SELECT,INSERT,UPDATE ON TABLE business_documents,business_correspondence TO samaneh_runtime;
GRANT SELECT,INSERT ON TABLE business_document_versions,business_correspondence_history TO samaneh_runtime;
COMMIT;

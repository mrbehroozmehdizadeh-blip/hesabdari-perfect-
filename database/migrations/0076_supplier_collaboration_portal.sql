-- Stage 7 batch 34: supplier collaboration and federated portal membership.
BEGIN;
INSERT INTO authorization_permissions(permission_code,description) VALUES
 ('SUPPLIER_COLLAB_READ','مشاهده تعاملات و درخواست‌های تأمین‌کنندگان'),
 ('SUPPLIER_COLLAB_MANAGE','ایجاد و مدیریت تعاملات تأمین‌کنندگان'),
 ('SUPPLIER_PORTAL_ADMIN','مدیریت دسترسی هویت‌های بیرونی تأمین‌کنندگان')
ON CONFLICT(permission_code) DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code)
SELECT 'FINANCE_ADMIN',permission_code FROM authorization_permissions
WHERE permission_code IN('SUPPLIER_COLLAB_READ','SUPPLIER_COLLAB_MANAGE','SUPPLIER_PORTAL_ADMIN') ON CONFLICT DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code) VALUES
 ('FINANCE_VIEWER','SUPPLIER_COLLAB_READ'),
 ('FINANCE_ACCOUNTANT','SUPPLIER_COLLAB_READ'),('FINANCE_ACCOUNTANT','SUPPLIER_COLLAB_MANAGE'),
 ('FINANCE_ACCOUNTANT','SUPPLIER_PORTAL_ADMIN')
ON CONFLICT DO NOTHING;

CREATE TABLE supplier_portal_memberships(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL, partner_id uuid NOT NULL,
 identity_issuer varchar(300) NOT NULL, identity_subject varchar(300) NOT NULL,
 email varchar(254) NOT NULL, display_name varchar(160) NOT NULL,
 status varchar(12) NOT NULL DEFAULT 'INVITED',
 invited_by uuid NOT NULL, invited_at timestamptz NOT NULL DEFAULT now(),
 activated_at timestamptz, revoked_at timestamptz,
 CONSTRAINT fk_supplier_portal_partner FOREIGN KEY(tenant_id,company_id,partner_id) REFERENCES business_partners(tenant_id,company_id,id),
 CONSTRAINT uq_supplier_portal_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_supplier_portal_identity UNIQUE(tenant_id,company_id,identity_issuer,identity_subject),
 CONSTRAINT ck_supplier_portal_email CHECK(position('@' in email)>1),
 CONSTRAINT ck_supplier_portal_status CHECK(status IN('INVITED','ACTIVE','REVOKED')),
 CONSTRAINT ck_supplier_portal_activation CHECK((status='INVITED' AND activated_at IS NULL AND revoked_at IS NULL) OR
  (status='ACTIVE' AND activated_at IS NOT NULL AND revoked_at IS NULL) OR
  (status='REVOKED' AND revoked_at IS NOT NULL))
);
CREATE INDEX ix_supplier_portal_partner ON supplier_portal_memberships(tenant_id,company_id,partner_id,status);

CREATE TABLE supplier_collaboration_requests(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL, supplier_partner_id uuid NOT NULL,
 request_number varchar(50) NOT NULL, request_type varchar(18) NOT NULL,
 subject varchar(250) NOT NULL, description varchar(4000) NOT NULL DEFAULT '',
 status varchar(16) NOT NULL DEFAULT 'OPEN',
 source_contract_id uuid, source_document_id uuid,
 due_at timestamptz, submitted_at timestamptz, resolved_at timestamptz,
 created_by uuid NOT NULL, created_at timestamptz NOT NULL DEFAULT now(), updated_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_supplier_request_partner FOREIGN KEY(tenant_id,company_id,supplier_partner_id) REFERENCES business_partners(tenant_id,company_id,id),
 CONSTRAINT fk_supplier_request_contract FOREIGN KEY(tenant_id,company_id,source_contract_id) REFERENCES business_contracts(tenant_id,company_id,id),
 CONSTRAINT fk_supplier_request_document FOREIGN KEY(tenant_id,company_id,source_document_id) REFERENCES business_documents(tenant_id,company_id,id),
 CONSTRAINT uq_supplier_request_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_supplier_request_number UNIQUE(tenant_id,company_id,request_number),
 CONSTRAINT ck_supplier_request_type CHECK(request_type IN('RFQ','DOCUMENT','QUALITY','DELIVERY','GENERAL')),
 CONSTRAINT ck_supplier_request_status CHECK(status IN('OPEN','SUBMITTED','ACCEPTED','DECLINED','CLOSED')),
 CONSTRAINT ck_supplier_request_subject CHECK(length(btrim(subject)) BETWEEN 1 AND 250),
 CONSTRAINT ck_supplier_request_description CHECK(length(description)<=4000),
 CONSTRAINT ck_supplier_request_lifecycle CHECK((status='OPEN' AND submitted_at IS NULL AND resolved_at IS NULL) OR
  (status='SUBMITTED' AND submitted_at IS NOT NULL AND resolved_at IS NULL) OR
  (status IN('ACCEPTED','DECLINED','CLOSED') AND resolved_at IS NOT NULL))
);
CREATE INDEX ix_supplier_requests_queue ON supplier_collaboration_requests(tenant_id,company_id,supplier_partner_id,status,due_at);
CREATE TABLE supplier_collaboration_messages(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL, request_id uuid NOT NULL,
 sender_membership_id uuid, sender_user_id uuid,
 message_body varchar(5000) NOT NULL, document_id uuid,
 created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_supplier_message_request FOREIGN KEY(tenant_id,company_id,request_id) REFERENCES supplier_collaboration_requests(tenant_id,company_id,id),
 CONSTRAINT fk_supplier_message_membership FOREIGN KEY(tenant_id,company_id,sender_membership_id) REFERENCES supplier_portal_memberships(tenant_id,company_id,id),
 CONSTRAINT fk_supplier_message_document FOREIGN KEY(tenant_id,company_id,document_id) REFERENCES business_documents(tenant_id,company_id,id),
 CONSTRAINT ck_supplier_message_sender CHECK((sender_membership_id IS NULL)<>(sender_user_id IS NULL)),
 CONSTRAINT ck_supplier_message_body CHECK(length(btrim(message_body)) BETWEEN 1 AND 5000)
);
CREATE INDEX ix_supplier_messages_thread ON supplier_collaboration_messages(tenant_id,company_id,request_id,created_at,id);

CREATE TABLE supplier_collaboration_history(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL, request_id uuid NOT NULL,
 from_status varchar(16), to_status varchar(16) NOT NULL, note varchar(2000) NOT NULL DEFAULT '',
 changed_by uuid, changed_by_membership_id uuid, changed_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_supplier_history_request FOREIGN KEY(tenant_id,company_id,request_id) REFERENCES supplier_collaboration_requests(tenant_id,company_id,id),
 CONSTRAINT fk_supplier_history_membership FOREIGN KEY(tenant_id,company_id,changed_by_membership_id) REFERENCES supplier_portal_memberships(tenant_id,company_id,id),
 CONSTRAINT ck_supplier_history_actor CHECK((changed_by IS NULL)<>(changed_by_membership_id IS NULL)),
 CONSTRAINT ck_supplier_history_status CHECK(to_status IN('OPEN','SUBMITTED','ACCEPTED','DECLINED','CLOSED'))
);
CREATE INDEX ix_supplier_history_request ON supplier_collaboration_history(tenant_id,company_id,request_id,changed_at,id);

CREATE OR REPLACE FUNCTION prevent_supplier_collaboration_history_mutation()
RETURNS trigger LANGUAGE plpgsql AS $supplier_history$
BEGIN RAISE EXCEPTION 'Supplier collaboration history is append-only'; END $supplier_history$;
CREATE TRIGGER trg_supplier_collaboration_history_immutable BEFORE UPDATE OR DELETE ON supplier_collaboration_history
 FOR EACH ROW EXECUTE FUNCTION prevent_supplier_collaboration_history_mutation();
CREATE TRIGGER trg_supplier_collaboration_messages_immutable BEFORE UPDATE OR DELETE ON supplier_collaboration_messages
 FOR EACH ROW EXECUTE FUNCTION prevent_supplier_collaboration_history_mutation();

DO $supplier_rls$
DECLARE t text;
BEGIN
 FOREACH t IN ARRAY ARRAY['supplier_portal_memberships','supplier_collaboration_requests','supplier_collaboration_messages','supplier_collaboration_history'] LOOP
  EXECUTE format('ALTER TABLE %I ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('ALTER TABLE %I FORCE ROW LEVEL SECURITY',t);
  EXECUTE format('CREATE POLICY %I ON %I USING(tenant_id=nullif(current_setting(''app.tenant_id'',true),'''')::uuid) WITH CHECK(tenant_id=nullif(current_setting(''app.tenant_id'',true),'''')::uuid)','tenant_isolation_'||t,t);
 END LOOP;
END $supplier_rls$;
GRANT SELECT,INSERT,UPDATE ON TABLE supplier_portal_memberships,supplier_collaboration_requests TO samaneh_runtime;
GRANT SELECT,INSERT ON TABLE supplier_collaboration_messages,supplier_collaboration_history TO samaneh_runtime;
COMMIT;

BEGIN;
CREATE TABLE company_invitations(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,
 email_normalized varchar(320) NOT NULL,
 role_code varchar(60) NOT NULL REFERENCES company_roles(role_code) ON UPDATE RESTRICT ON DELETE RESTRICT,
 token_hash bytea NOT NULL,created_by uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT now(),
 expires_at timestamptz NOT NULL,accepted_at timestamptz NULL,accepted_by uuid NULL,revoked_at timestamptz NULL,
 CONSTRAINT fk_company_invitation_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT uq_company_invitation_token_hash UNIQUE(token_hash),
 CONSTRAINT ck_company_invitation_email CHECK(length(email_normalized) BETWEEN 3 AND 320),
 CONSTRAINT ck_company_invitation_token_hash CHECK(octet_length(token_hash)=32),
 CONSTRAINT ck_company_invitation_expiry CHECK(expires_at>created_at),
 CONSTRAINT ck_company_invitation_terminal_state CHECK(NOT(accepted_at IS NOT NULL AND revoked_at IS NOT NULL)),
 CONSTRAINT ck_company_invitation_accept_pair CHECK((accepted_at IS NULL AND accepted_by IS NULL) OR (accepted_at IS NOT NULL AND accepted_by IS NOT NULL)),
 CONSTRAINT ck_company_invitation_role CHECK(role_code<>'FINANCE_ADMIN')
);
CREATE UNIQUE INDEX uq_company_invitation_pending_email ON company_invitations(tenant_id,company_id,email_normalized)
 WHERE accepted_at IS NULL AND revoked_at IS NULL;
CREATE INDEX ix_company_invitations_company_created ON company_invitations(tenant_id,company_id,created_at DESC);
ALTER TABLE company_invitations ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_company_invitations ON company_invitations
 USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid)
 WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
COMMIT;

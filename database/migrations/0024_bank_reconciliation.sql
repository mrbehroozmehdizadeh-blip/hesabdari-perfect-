-- Bank accounts are mapped to existing chart-of-account posting accounts.
-- Imported statements are immutable source evidence; matches are separately audited.
BEGIN;

-- Composite keys support tenant/company-safe foreign keys to ledger source rows.
ALTER TABLE general_ledger_lines
    ADD CONSTRAINT uq_gl_tenant_company_id UNIQUE (tenant_id,company_id,id);

CREATE TABLE bank_accounts (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL,
    company_id uuid NOT NULL,
    ledger_account_id uuid NOT NULL,
    bank_name varchar(160) NOT NULL,
    account_title varchar(160) NOT NULL,
    account_number_masked varchar(80) NOT NULL DEFAULT '',
    currency_code char(3) NOT NULL,
    is_active boolean NOT NULL DEFAULT true,
    created_by uuid NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT fk_bank_account_company FOREIGN KEY (tenant_id,company_id)
        REFERENCES companies(tenant_id,id),
    CONSTRAINT fk_bank_account_ledger FOREIGN KEY (tenant_id,company_id,ledger_account_id)
        REFERENCES accounts(tenant_id,company_id,id),
    CONSTRAINT uq_bank_account_tenant_company_id UNIQUE (tenant_id,company_id,id),
    CONSTRAINT uq_bank_account_ledger UNIQUE (tenant_id,company_id,ledger_account_id),
    CONSTRAINT ck_bank_account_currency CHECK (currency_code ~ '^[A-Z]{3}$')
);

CREATE TABLE bank_statements (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL,
    company_id uuid NOT NULL,
    bank_account_id uuid NOT NULL,
    statement_reference varchar(120) NOT NULL,
    statement_date date NOT NULL,
    opening_balance numeric(28,8) NOT NULL,
    closing_balance numeric(28,8) NOT NULL,
    row_count integer NOT NULL,
    imported_by uuid NOT NULL,
    imported_at timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT fk_bank_statement_account FOREIGN KEY (tenant_id,company_id,bank_account_id)
        REFERENCES bank_accounts(tenant_id,company_id,id),
    CONSTRAINT uq_bank_statement_tenant_company_id UNIQUE (tenant_id,company_id,id),
    CONSTRAINT uq_bank_statement_reference UNIQUE (tenant_id,company_id,bank_account_id,statement_reference),
    CONSTRAINT ck_bank_statement_row_count CHECK (row_count BETWEEN 1 AND 100000)
);

CREATE TABLE bank_statement_lines (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL,
    company_id uuid NOT NULL,
    statement_id uuid NOT NULL,
    line_number integer NOT NULL,
    transaction_date date NOT NULL,
    bank_reference varchar(160) NOT NULL DEFAULT '',
    description varchar(500) NOT NULL DEFAULT '',
    amount numeric(28,8) NOT NULL,
    running_balance numeric(28,8) NULL,
    fingerprint char(64) NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT fk_bank_line_statement FOREIGN KEY (tenant_id,company_id,statement_id)
        REFERENCES bank_statements(tenant_id,company_id,id),
    CONSTRAINT uq_bank_line_tenant_company_id UNIQUE (tenant_id,company_id,id),
    CONSTRAINT uq_bank_line_number UNIQUE (tenant_id,statement_id,line_number),
    CONSTRAINT uq_bank_line_fingerprint UNIQUE (tenant_id,company_id,statement_id,fingerprint),
    CONSTRAINT ck_bank_line_number CHECK (line_number > 0),
    CONSTRAINT ck_bank_line_amount CHECK (amount <> 0)
);

CREATE TABLE bank_reconciliation_matches (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL,
    company_id uuid NOT NULL,
    bank_statement_line_id uuid NOT NULL,
    general_ledger_line_id uuid NOT NULL,
    matched_by uuid NOT NULL,
    matched_at timestamptz NOT NULL DEFAULT now(),
    match_method varchar(20) NOT NULL DEFAULT 'MANUAL',
    CONSTRAINT fk_bank_match_source FOREIGN KEY (tenant_id,company_id,bank_statement_line_id)
        REFERENCES bank_statement_lines(tenant_id,company_id,id),
    CONSTRAINT fk_bank_match_ledger FOREIGN KEY (tenant_id,company_id,general_ledger_line_id)
        REFERENCES general_ledger_lines(tenant_id,company_id,id),
    CONSTRAINT uq_bank_match_source UNIQUE (tenant_id,company_id,bank_statement_line_id),
    CONSTRAINT uq_bank_match_ledger UNIQUE (tenant_id,company_id,general_ledger_line_id),
    CONSTRAINT ck_bank_match_method CHECK (match_method IN ('MANUAL','CONFIRMED_SUGGESTION'))
);

CREATE INDEX ix_bank_statements_account_date
    ON bank_statements(tenant_id,company_id,bank_account_id,statement_date DESC);
CREATE INDEX ix_bank_lines_statement_date
    ON bank_statement_lines(tenant_id,company_id,statement_id,transaction_date);
CREATE INDEX ix_bank_match_ledger
    ON bank_reconciliation_matches(tenant_id,company_id,general_ledger_line_id);

ALTER TABLE bank_accounts ENABLE ROW LEVEL SECURITY;
ALTER TABLE bank_statements ENABLE ROW LEVEL SECURITY;
ALTER TABLE bank_statement_lines ENABLE ROW LEVEL SECURITY;
ALTER TABLE bank_reconciliation_matches ENABLE ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation_bank_accounts ON bank_accounts
 USING (tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid)
 WITH CHECK (tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
CREATE POLICY tenant_isolation_bank_statements ON bank_statements
 USING (tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid)
 WITH CHECK (tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
CREATE POLICY tenant_isolation_bank_lines ON bank_statement_lines
 USING (tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid)
 WITH CHECK (tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
CREATE POLICY tenant_isolation_bank_matches ON bank_reconciliation_matches
 USING (tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid)
 WITH CHECK (tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);

INSERT INTO authorization_permissions(permission_code,description) VALUES
 ('BANK_READ','مشاهده حساب‌های بانکی و صورت‌حساب‌ها'),
 ('BANK_MANAGE','تعریف و نگهداری حساب بانکی'),
 ('BANK_IMPORT','ورود صورت‌حساب بانکی'),
 ('BANK_RECONCILE','تطبیق دستی صورت‌حساب با دفتر کل');

INSERT INTO role_permissions(role_code,permission_code)
SELECT 'FINANCE_ADMIN',permission_code FROM authorization_permissions
 WHERE permission_code LIKE 'BANK_%';

INSERT INTO role_permissions(role_code,permission_code) VALUES
 ('FINANCE_VIEWER','BANK_READ'),
 ('FINANCE_ACCOUNTANT','BANK_READ'),
 ('FINANCE_ACCOUNTANT','BANK_IMPORT'),
 ('FINANCE_ACCOUNTANT','BANK_RECONCILE');

COMMIT;

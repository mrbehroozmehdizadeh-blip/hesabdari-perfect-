-- Deterministic, tenant-scoped rules for classifying imported bank statement lines.
BEGIN;
CREATE TABLE bank_transaction_rules (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL,
    company_id uuid NOT NULL,
    rule_name varchar(120) NOT NULL,
    category varchar(30) NOT NULL,
    match_type varchar(30) NOT NULL,
    match_value varchar(160) NOT NULL,
    direction varchar(12) NOT NULL DEFAULT 'ANY',
    counterpart_account_id uuid NOT NULL,
    priority integer NOT NULL DEFAULT 100,
    is_active boolean NOT NULL DEFAULT true,
    created_by uuid NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT fk_bank_rule_company FOREIGN KEY (tenant_id,company_id) REFERENCES companies(tenant_id,id),
    CONSTRAINT fk_bank_rule_account FOREIGN KEY (tenant_id,company_id,counterpart_account_id) REFERENCES accounts(tenant_id,company_id,id),
    CONSTRAINT uq_bank_rule_tenant_company_id UNIQUE (tenant_id,company_id,id),
    CONSTRAINT ck_bank_rule_category CHECK (category IN ('BANK_FEE','INTEREST_INCOME','TAX','TRANSFER','OTHER')),
    CONSTRAINT ck_bank_rule_match_type CHECK (match_type IN ('DESCRIPTION_CONTAINS','DESCRIPTION_PREFIX','EXACT_REFERENCE')),
    CONSTRAINT ck_bank_rule_direction CHECK (direction IN ('ANY','DEPOSIT','WITHDRAWAL')),
    CONSTRAINT ck_bank_rule_priority CHECK (priority BETWEEN 1 AND 10000),
    CONSTRAINT ck_bank_rule_value CHECK (length(btrim(match_value)) BETWEEN 1 AND 160)
);
CREATE INDEX ix_bank_rules_active_priority ON bank_transaction_rules(tenant_id,company_id,priority) WHERE is_active;
ALTER TABLE bank_transaction_rules ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_bank_transaction_rules ON bank_transaction_rules
 USING (tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid)
 WITH CHECK (tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
COMMIT;

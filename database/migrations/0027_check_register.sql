-- Tenant-scoped cheque register, lifecycle history and due-date monitoring.
BEGIN;

CREATE TABLE financial_instruments (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL,
    company_id uuid NOT NULL,
    instrument_type varchar(24) NOT NULL DEFAULT 'CHEQUE',
    direction varchar(12) NOT NULL,
    instrument_number varchar(100) NOT NULL,
    counterparty_name varchar(200) NOT NULL,
    bank_name varchar(160) NOT NULL DEFAULT '',
    bank_account_id uuid NULL,
    issue_date date NOT NULL,
    due_date date NOT NULL,
    amount numeric(28,8) NOT NULL,
    currency_code char(3) NOT NULL,
    status varchar(16) NOT NULL,
    description varchar(500) NOT NULL DEFAULT '',
    created_by uuid NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT fk_financial_instrument_company FOREIGN KEY (tenant_id,company_id)
        REFERENCES companies(tenant_id,id),
    CONSTRAINT fk_financial_instrument_bank FOREIGN KEY (tenant_id,company_id,bank_account_id)
        REFERENCES bank_accounts(tenant_id,company_id,id),
    CONSTRAINT uq_financial_instrument_tenant_company_id UNIQUE (tenant_id,company_id,id),
    CONSTRAINT ck_financial_instrument_type CHECK (instrument_type IN ('CHEQUE')),
    CONSTRAINT ck_financial_instrument_direction CHECK (direction IN ('RECEIVED','ISSUED')),
    CONSTRAINT ck_financial_instrument_number CHECK (length(btrim(instrument_number)) BETWEEN 1 AND 100),
    CONSTRAINT ck_financial_instrument_counterparty CHECK (length(btrim(counterparty_name)) BETWEEN 1 AND 200),
    CONSTRAINT ck_financial_instrument_dates CHECK (due_date >= issue_date),
    CONSTRAINT ck_financial_instrument_amount CHECK (amount > 0),
    CONSTRAINT ck_financial_instrument_currency CHECK (currency_code ~ '^[A-Z]{3}$'),
    CONSTRAINT ck_financial_instrument_status CHECK (
        (direction='RECEIVED' AND status IN ('RECEIVED','DEPOSITED','CLEARED','BOUNCED','CANCELLED')) OR
        (direction='ISSUED' AND status IN ('ISSUED','PAID','BOUNCED','CANCELLED'))
    )
);

CREATE UNIQUE INDEX uq_financial_instrument_number
    ON financial_instruments(tenant_id,company_id,direction,
       coalesce(bank_account_id,'00000000-0000-0000-0000-000000000000'::uuid),instrument_number);
CREATE INDEX ix_financial_instruments_due
    ON financial_instruments(tenant_id,company_id,due_date,status,direction);

CREATE TABLE financial_instrument_status_history (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL,
    company_id uuid NOT NULL,
    instrument_id uuid NOT NULL,
    from_status varchar(16) NULL,
    to_status varchar(16) NOT NULL,
    changed_by uuid NOT NULL,
    change_note varchar(500) NOT NULL DEFAULT '',
    changed_at timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT fk_instrument_history_instrument FOREIGN KEY (tenant_id,company_id,instrument_id)
        REFERENCES financial_instruments(tenant_id,company_id,id),
    CONSTRAINT ck_instrument_history_from CHECK (
        from_status IS NULL OR from_status IN ('RECEIVED','ISSUED','DEPOSITED','CLEARED','BOUNCED','PAID','CANCELLED')
    ),
    CONSTRAINT ck_instrument_history_to CHECK (
        to_status IN ('RECEIVED','ISSUED','DEPOSITED','CLEARED','BOUNCED','PAID','CANCELLED')
    )
);
CREATE INDEX ix_instrument_history_timeline
    ON financial_instrument_status_history(tenant_id,company_id,instrument_id,changed_at DESC);

ALTER TABLE financial_instruments ENABLE ROW LEVEL SECURITY;
ALTER TABLE financial_instrument_status_history ENABLE ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation_financial_instruments ON financial_instruments
 USING (tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid)
 WITH CHECK (tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
CREATE POLICY tenant_isolation_instrument_history ON financial_instrument_status_history
 USING (tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid)
 WITH CHECK (tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);

INSERT INTO authorization_permissions(permission_code,description) VALUES
 ('CHECKS_READ','مشاهده دفتر چک‌ها و سررسیدها'),
 ('CHECKS_MANAGE','ثبت چک و تغییر وضعیت چرخه آن');

INSERT INTO role_permissions(role_code,permission_code) VALUES
 ('FINANCE_ADMIN','CHECKS_READ'),
 ('FINANCE_ADMIN','CHECKS_MANAGE'),
 ('FINANCE_VIEWER','CHECKS_READ'),
 ('FINANCE_ACCOUNTANT','CHECKS_READ'),
 ('FINANCE_ACCOUNTANT','CHECKS_MANAGE')
ON CONFLICT DO NOTHING;

COMMIT;

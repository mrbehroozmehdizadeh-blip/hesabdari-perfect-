-- Enforce approved budget controls at general-ledger posting.
BEGIN;
CREATE UNIQUE INDEX uq_budget_active_approved_version
 ON budget_headers(tenant_id,company_id,budget_code,fiscal_year)
 WHERE budget_status='APPROVED';
CREATE TABLE budget_control_policies(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,
 control_mode varchar(8) NOT NULL DEFAULT 'WARN',tolerance_percent numeric(9,4) NOT NULL DEFAULT 0,
 apply_to_revenue boolean NOT NULL DEFAULT false,updated_by uuid NOT NULL,updated_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_budget_control_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT uq_budget_control_company UNIQUE(tenant_id,company_id),
 CONSTRAINT ck_budget_control_mode CHECK(control_mode IN('WARN','BLOCK')),
 CONSTRAINT ck_budget_control_tolerance CHECK(tolerance_percent>=0 AND tolerance_percent<=1000)
);
CREATE TABLE budget_control_events(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,
 journal_entry_id uuid NOT NULL,fiscal_period_id uuid NOT NULL,account_id uuid NOT NULL,
 cost_center_id uuid,cost_element_id uuid,account_class varchar(12) NOT NULL,
 budget_amount numeric(28,8) NOT NULL,posted_actual numeric(28,8) NOT NULL,
 proposed_actual numeric(28,8) NOT NULL,threshold_amount numeric(28,8) NOT NULL,
 variance_amount numeric(28,8) NOT NULL,control_action varchar(8) NOT NULL,
 actor_id uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_budget_control_event_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT fk_budget_control_event_journal FOREIGN KEY(tenant_id,company_id,journal_entry_id) REFERENCES journal_entries(tenant_id,company_id,id),
 CONSTRAINT fk_budget_control_event_period FOREIGN KEY(tenant_id,company_id,fiscal_period_id) REFERENCES fiscal_periods(tenant_id,company_id,id),
 CONSTRAINT fk_budget_control_event_account FOREIGN KEY(tenant_id,company_id,account_id) REFERENCES accounts(tenant_id,company_id,id),
 CONSTRAINT fk_budget_control_event_center FOREIGN KEY(tenant_id,company_id,cost_center_id) REFERENCES cost_centers(tenant_id,company_id,id),
 CONSTRAINT fk_budget_control_event_element FOREIGN KEY(tenant_id,company_id,cost_element_id) REFERENCES cost_elements(tenant_id,company_id,id),
 CONSTRAINT ck_budget_control_event_class CHECK(account_class IN('EXPENSE','REVENUE')),
 CONSTRAINT ck_budget_control_event_action CHECK(control_action IN('WARN','BLOCK')),
 CONSTRAINT uq_budget_control_event_dimension UNIQUE NULLS NOT DISTINCT(tenant_id,company_id,journal_entry_id,account_id,cost_center_id,cost_element_id)
);
CREATE INDEX ix_budget_control_events_journal ON budget_control_events(tenant_id,company_id,journal_entry_id,created_at DESC);
ALTER TABLE budget_control_policies ENABLE ROW LEVEL SECURITY;
ALTER TABLE budget_control_events ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_budget_control_policies ON budget_control_policies USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
CREATE POLICY tenant_budget_control_events ON budget_control_events USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
INSERT INTO authorization_permissions(permission_code,description) VALUES
 ('BUDGET_CONTROL_READ','مشاهده سیاست کنترل بودجه و رویدادهای انحراف'),
 ('BUDGET_CONTROL_MANAGE','تنظیم کنترل هشدار یا مسدودسازی اضافه‌بودجه')
 ON CONFLICT(permission_code) DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code) VALUES
 ('FINANCE_ADMIN','BUDGET_CONTROL_READ'),('FINANCE_ADMIN','BUDGET_CONTROL_MANAGE'),
 ('FINANCE_VIEWER','BUDGET_CONTROL_READ'),('FINANCE_ACCOUNTANT','BUDGET_CONTROL_READ')
 ON CONFLICT DO NOTHING;
COMMIT;

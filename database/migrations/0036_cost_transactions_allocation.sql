-- Cost transactions and overhead allocation through balanced journal drafts.
BEGIN;
CREATE TABLE cost_transactions(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,
 transaction_number varchar(60) NOT NULL,transaction_date date NOT NULL,fiscal_period_id uuid NOT NULL,
 cost_center_id uuid NOT NULL,cost_element_id uuid NOT NULL,expense_account_id uuid NOT NULL,offset_account_id uuid NOT NULL,
 amount numeric(28,8) NOT NULL,quantity numeric(28,8) NOT NULL DEFAULT 0,description varchar(500) NOT NULL DEFAULT '',
 created_by uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_cost_tx_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT fk_cost_tx_period FOREIGN KEY(tenant_id,company_id,fiscal_period_id) REFERENCES fiscal_periods(tenant_id,company_id,id),
 CONSTRAINT fk_cost_tx_center FOREIGN KEY(tenant_id,company_id,cost_center_id) REFERENCES cost_centers(tenant_id,company_id,id),
 CONSTRAINT fk_cost_tx_element FOREIGN KEY(tenant_id,company_id,cost_element_id) REFERENCES cost_elements(tenant_id,company_id,id),
 CONSTRAINT fk_cost_tx_expense FOREIGN KEY(tenant_id,company_id,expense_account_id) REFERENCES accounts(tenant_id,company_id,id),
 CONSTRAINT fk_cost_tx_offset FOREIGN KEY(tenant_id,company_id,offset_account_id) REFERENCES accounts(tenant_id,company_id,id),
 CONSTRAINT uq_cost_tx_tenant_company_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_cost_tx_number UNIQUE(tenant_id,company_id,transaction_number),
 CONSTRAINT ck_cost_tx_amount CHECK(amount>0 AND quantity>=0),
 CONSTRAINT ck_cost_tx_accounts CHECK(expense_account_id<>offset_account_id)
);
CREATE TABLE cost_allocation_rules(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,
 cost_element_id uuid NOT NULL,source_cost_center_id uuid NOT NULL,target_cost_center_id uuid NOT NULL,
 allocation_weight numeric(18,12) NOT NULL,is_active boolean NOT NULL DEFAULT true,
 created_by uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_cost_rule_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT fk_cost_rule_element FOREIGN KEY(tenant_id,company_id,cost_element_id) REFERENCES cost_elements(tenant_id,company_id,id),
 CONSTRAINT fk_cost_rule_source FOREIGN KEY(tenant_id,company_id,source_cost_center_id) REFERENCES cost_centers(tenant_id,company_id,id),
 CONSTRAINT fk_cost_rule_target FOREIGN KEY(tenant_id,company_id,target_cost_center_id) REFERENCES cost_centers(tenant_id,company_id,id),
 CONSTRAINT uq_cost_rule_target UNIQUE(tenant_id,company_id,cost_element_id,source_cost_center_id,target_cost_center_id),
 CONSTRAINT ck_cost_rule_weight CHECK(allocation_weight>0 AND allocation_weight<=1),
 CONSTRAINT ck_cost_rule_centers CHECK(source_cost_center_id<>target_cost_center_id)
);
CREATE TABLE cost_allocation_batches(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,
 batch_number varchar(60) NOT NULL,fiscal_period_id uuid NOT NULL,cost_element_id uuid NOT NULL,
 source_cost_center_id uuid NOT NULL,total_amount numeric(28,8) NOT NULL,
 created_by uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_cost_batch_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT fk_cost_batch_period FOREIGN KEY(tenant_id,company_id,fiscal_period_id) REFERENCES fiscal_periods(tenant_id,company_id,id),
 CONSTRAINT fk_cost_batch_element FOREIGN KEY(tenant_id,company_id,cost_element_id) REFERENCES cost_elements(tenant_id,company_id,id),
 CONSTRAINT fk_cost_batch_center FOREIGN KEY(tenant_id,company_id,source_cost_center_id) REFERENCES cost_centers(tenant_id,company_id,id),
 CONSTRAINT uq_cost_batch_tenant_company_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_cost_batch_number UNIQUE(tenant_id,company_id,batch_number),
 CONSTRAINT ck_cost_batch_amount CHECK(total_amount>0)
);
CREATE TABLE cost_allocation_batch_sources(
 tenant_id uuid NOT NULL,company_id uuid NOT NULL,batch_id uuid NOT NULL,source_cost_transaction_id uuid NOT NULL,
 source_amount numeric(28,8) NOT NULL,
 PRIMARY KEY(tenant_id,company_id,batch_id,source_cost_transaction_id),
 CONSTRAINT fk_cost_batch_source_batch FOREIGN KEY(tenant_id,company_id,batch_id) REFERENCES cost_allocation_batches(tenant_id,company_id,id),
 CONSTRAINT fk_cost_batch_source_transaction FOREIGN KEY(tenant_id,company_id,source_cost_transaction_id) REFERENCES cost_transactions(tenant_id,company_id,id),
 CONSTRAINT ck_cost_batch_source_amount CHECK(source_amount>0)
);
CREATE TABLE cost_allocation_batch_lines(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,batch_id uuid NOT NULL,
 source_cost_transaction_id uuid NOT NULL,target_cost_center_id uuid NOT NULL,
 allocation_weight numeric(18,12) NOT NULL,allocated_amount numeric(28,8) NOT NULL,
 CONSTRAINT fk_cost_batch_line_source FOREIGN KEY(tenant_id,company_id,batch_id,source_cost_transaction_id)
  REFERENCES cost_allocation_batch_sources(tenant_id,company_id,batch_id,source_cost_transaction_id),
 CONSTRAINT fk_cost_batch_line_target FOREIGN KEY(tenant_id,company_id,target_cost_center_id) REFERENCES cost_centers(tenant_id,company_id,id),
 CONSTRAINT uq_cost_batch_line_target UNIQUE(tenant_id,company_id,batch_id,source_cost_transaction_id,target_cost_center_id),
 CONSTRAINT ck_cost_batch_line_values CHECK(allocation_weight>0 AND allocation_weight<=1 AND allocated_amount>0)
);
CREATE INDEX ix_cost_transactions_period_center ON cost_transactions(tenant_id,company_id,fiscal_period_id,cost_center_id,cost_element_id);
CREATE INDEX ix_cost_alloc_rules_source ON cost_allocation_rules(tenant_id,company_id,cost_element_id,source_cost_center_id,is_active);
CREATE INDEX ix_cost_allocation_sources_transaction ON cost_allocation_batch_sources(tenant_id,company_id,source_cost_transaction_id,batch_id);

ALTER TABLE cost_transactions ENABLE ROW LEVEL SECURITY;
ALTER TABLE cost_allocation_rules ENABLE ROW LEVEL SECURITY;
ALTER TABLE cost_allocation_batches ENABLE ROW LEVEL SECURITY;
ALTER TABLE cost_allocation_batch_sources ENABLE ROW LEVEL SECURITY;
ALTER TABLE cost_allocation_batch_lines ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_cost_transactions ON cost_transactions USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
CREATE POLICY tenant_cost_allocation_rules ON cost_allocation_rules USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
CREATE POLICY tenant_cost_allocation_batches ON cost_allocation_batches USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
CREATE POLICY tenant_cost_allocation_sources ON cost_allocation_batch_sources USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
CREATE POLICY tenant_cost_allocation_lines ON cost_allocation_batch_lines USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);

CREATE OR REPLACE FUNCTION guard_cost_transaction_insert()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP<>'INSERT' OR current_setting('app.cost_transaction_posting',true) IS DISTINCT FROM 'on' THEN
  RAISE EXCEPTION 'Cost transactions are immutable and must be created through the journal workflow';
 END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_cost_transaction_append_only BEFORE INSERT OR UPDATE OR DELETE ON cost_transactions FOR EACH ROW EXECUTE FUNCTION guard_cost_transaction_insert();

CREATE OR REPLACE FUNCTION guard_cost_allocation_insert()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP<>'INSERT' OR current_setting('app.cost_allocation_posting',true) IS DISTINCT FROM 'on' THEN
  RAISE EXCEPTION 'Cost allocation records are append-only and require the allocation workflow';
 END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_cost_allocation_sources_append_only BEFORE INSERT OR UPDATE OR DELETE ON cost_allocation_batch_sources FOR EACH ROW EXECUTE FUNCTION guard_cost_allocation_insert();
CREATE TRIGGER trg_cost_allocation_lines_append_only BEFORE INSERT OR UPDATE OR DELETE ON cost_allocation_batch_lines FOR EACH ROW EXECUTE FUNCTION guard_cost_allocation_insert();
CREATE TRIGGER trg_cost_allocation_batches_append_only BEFORE INSERT OR UPDATE OR DELETE ON cost_allocation_batches FOR EACH ROW EXECUTE FUNCTION guard_cost_allocation_insert();

ALTER TABLE journal_entries ADD COLUMN source_cost_transaction_id uuid;
ALTER TABLE journal_entries ADD COLUMN source_cost_allocation_batch_id uuid;
ALTER TABLE journal_entries ADD CONSTRAINT fk_journal_source_cost_transaction
 FOREIGN KEY(tenant_id,company_id,source_cost_transaction_id) REFERENCES cost_transactions(tenant_id,company_id,id);
ALTER TABLE journal_entries ADD CONSTRAINT fk_journal_source_cost_allocation_batch
 FOREIGN KEY(tenant_id,company_id,source_cost_allocation_batch_id) REFERENCES cost_allocation_batches(tenant_id,company_id,id);
ALTER TABLE journal_entries DROP CONSTRAINT ck_journal_single_source_origin;
ALTER TABLE journal_entries ADD CONSTRAINT ck_journal_single_source_origin
 CHECK(num_nonnulls(source_invoice_id,source_invoice_settlement_id,source_treasury_instrument_id,source_bank_statement_line_id,source_inventory_document_id,source_fixed_asset_event_id,source_cost_transaction_id,source_cost_allocation_batch_id)<=1);
CREATE OR REPLACE FUNCTION guard_journal_source_origin_immutable()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF (NEW.source_invoice_id,NEW.source_invoice_settlement_id,NEW.source_treasury_instrument_id,NEW.source_bank_statement_line_id,NEW.source_inventory_document_id,NEW.source_fixed_asset_event_id,NEW.source_cost_transaction_id,NEW.source_cost_allocation_batch_id)
  IS DISTINCT FROM
    (OLD.source_invoice_id,OLD.source_invoice_settlement_id,OLD.source_treasury_instrument_id,OLD.source_bank_statement_line_id,OLD.source_inventory_document_id,OLD.source_fixed_asset_event_id,OLD.source_cost_transaction_id,OLD.source_cost_allocation_batch_id)
 THEN RAISE EXCEPTION 'Journal source-document provenance is immutable'; END IF;
 RETURN NEW;
END $$;
CREATE UNIQUE INDEX uq_journal_source_cost_transaction ON journal_entries(tenant_id,company_id,source_cost_transaction_id) WHERE source_cost_transaction_id IS NOT NULL;
CREATE UNIQUE INDEX uq_journal_source_cost_allocation_batch ON journal_entries(tenant_id,company_id,source_cost_allocation_batch_id) WHERE source_cost_allocation_batch_id IS NOT NULL;

INSERT INTO authorization_permissions(permission_code,description) VALUES
 ('COST_TRANSACTIONS_READ','مشاهده ثبت هزینه‌های مستقیم'),
 ('COST_TRANSACTIONS_MANAGE','ثبت هزینه مستقیم و ایجاد سند حسابداری'),
 ('COST_ALLOCATIONS_READ','مشاهده تخصیص سربار'),
 ('COST_ALLOCATIONS_MANAGE','تعریف قواعد و اجرای تخصیص هزینه')
 ON CONFLICT(permission_code) DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code)
 SELECT 'FINANCE_ADMIN',permission_code FROM authorization_permissions WHERE permission_code IN('COST_TRANSACTIONS_READ','COST_TRANSACTIONS_MANAGE','COST_ALLOCATIONS_READ','COST_ALLOCATIONS_MANAGE') ON CONFLICT DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code) VALUES
 ('FINANCE_VIEWER','COST_TRANSACTIONS_READ'),('FINANCE_VIEWER','COST_ALLOCATIONS_READ'),
 ('FINANCE_ACCOUNTANT','COST_TRANSACTIONS_READ'),('FINANCE_ACCOUNTANT','COST_TRANSACTIONS_MANAGE'),
 ('FINANCE_ACCOUNTANT','COST_ALLOCATIONS_READ'),('FINANCE_ACCOUNTANT','COST_ALLOCATIONS_MANAGE')
 ON CONFLICT DO NOTHING;
COMMIT;

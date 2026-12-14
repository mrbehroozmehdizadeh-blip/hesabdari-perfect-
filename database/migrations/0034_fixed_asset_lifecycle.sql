-- Fixed asset register and lifecycle events with immutable accounting provenance.
BEGIN;
CREATE TABLE fixed_asset_account_mappings(
 tenant_id uuid NOT NULL, company_id uuid NOT NULL,
 asset_account_id uuid NOT NULL, accumulated_depreciation_account_id uuid NOT NULL,
 depreciation_expense_account_id uuid NOT NULL, impairment_allowance_account_id uuid NOT NULL,
 impairment_expense_account_id uuid NOT NULL, disposal_gain_account_id uuid NOT NULL,
 disposal_loss_account_id uuid NOT NULL, updated_by uuid NOT NULL, updated_at timestamptz NOT NULL DEFAULT now(),
 PRIMARY KEY(tenant_id,company_id),
 CONSTRAINT fk_fam_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT fk_fam_asset FOREIGN KEY(tenant_id,company_id,asset_account_id) REFERENCES accounts(tenant_id,company_id,id),
 CONSTRAINT fk_fam_accum_dep FOREIGN KEY(tenant_id,company_id,accumulated_depreciation_account_id) REFERENCES accounts(tenant_id,company_id,id),
 CONSTRAINT fk_fam_dep_exp FOREIGN KEY(tenant_id,company_id,depreciation_expense_account_id) REFERENCES accounts(tenant_id,company_id,id),
 CONSTRAINT fk_fam_imp_allow FOREIGN KEY(tenant_id,company_id,impairment_allowance_account_id) REFERENCES accounts(tenant_id,company_id,id),
 CONSTRAINT fk_fam_imp_exp FOREIGN KEY(tenant_id,company_id,impairment_expense_account_id) REFERENCES accounts(tenant_id,company_id,id),
 CONSTRAINT fk_fam_gain FOREIGN KEY(tenant_id,company_id,disposal_gain_account_id) REFERENCES accounts(tenant_id,company_id,id),
 CONSTRAINT fk_fam_loss FOREIGN KEY(tenant_id,company_id,disposal_loss_account_id) REFERENCES accounts(tenant_id,company_id,id),
 CONSTRAINT ck_fam_distinct CHECK(
  asset_account_id<>accumulated_depreciation_account_id AND asset_account_id<>depreciation_expense_account_id AND
  asset_account_id<>impairment_allowance_account_id AND asset_account_id<>impairment_expense_account_id AND
  accumulated_depreciation_account_id<>impairment_allowance_account_id AND
  depreciation_expense_account_id<>impairment_expense_account_id AND disposal_gain_account_id<>disposal_loss_account_id)
);
CREATE TABLE fixed_assets(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(), tenant_id uuid NOT NULL, company_id uuid NOT NULL,
 asset_code varchar(60) NOT NULL, asset_name varchar(220) NOT NULL,
 acquisition_date date NOT NULL, acquisition_cost numeric(28,8) NOT NULL,
 residual_value numeric(28,8) NOT NULL DEFAULT 0, useful_life_months integer NOT NULL,
 warehouse_id uuid NOT NULL, asset_status varchar(12) NOT NULL DEFAULT 'ACTIVE',
 created_by uuid NOT NULL, created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_fixed_asset_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT fk_fixed_asset_warehouse FOREIGN KEY(tenant_id,company_id,warehouse_id) REFERENCES inventory_warehouses(tenant_id,company_id,id),
 CONSTRAINT uq_fixed_asset_tenant_company_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_fixed_asset_code UNIQUE(tenant_id,company_id,asset_code),
 CONSTRAINT ck_fixed_asset_values CHECK(acquisition_cost>0 AND residual_value>=0 AND residual_value<=acquisition_cost AND useful_life_months BETWEEN 1 AND 1200),
 CONSTRAINT ck_fixed_asset_status CHECK(asset_status IN('ACTIVE','DISPOSED'))
);
CREATE TABLE fixed_asset_events(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(), tenant_id uuid NOT NULL, company_id uuid NOT NULL,
 asset_id uuid NOT NULL, event_type varchar(16) NOT NULL, document_number varchar(60) NOT NULL,
 event_date date NOT NULL, amount numeric(28,8) NOT NULL DEFAULT 0, period_months integer NOT NULL DEFAULT 0,
 period_start date, period_end date, target_warehouse_id uuid, description varchar(500) NOT NULL DEFAULT '',
 created_by uuid NOT NULL, created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_fae_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT fk_fae_asset FOREIGN KEY(tenant_id,company_id,asset_id) REFERENCES fixed_assets(tenant_id,company_id,id),
 CONSTRAINT fk_fae_target_warehouse FOREIGN KEY(tenant_id,company_id,target_warehouse_id) REFERENCES inventory_warehouses(tenant_id,company_id,id),
 CONSTRAINT uq_fae_tenant_company_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_fae_document_number UNIQUE(tenant_id,company_id,document_number),
 CONSTRAINT ck_fae_type CHECK(event_type IN('ACQUISITION','DEPRECIATION','IMPAIRMENT','DISPOSAL','TRANSFER')),
 CONSTRAINT ck_fae_amount CHECK(amount>=0),
 CONSTRAINT ck_fae_event_amount_positive CHECK((event_type IN('ACQUISITION','DEPRECIATION','IMPAIRMENT') AND amount>0) OR (event_type='DISPOSAL' AND amount>=0) OR (event_type='TRANSFER' AND amount=0)),
 CONSTRAINT ck_fae_depreciation_period CHECK((event_type='DEPRECIATION' AND period_months BETWEEN 1 AND 1200 AND period_start IS NOT NULL AND period_end IS NOT NULL AND period_end>=period_start) OR (event_type<>'DEPRECIATION' AND period_months=0 AND period_start IS NULL AND period_end IS NULL)),
 CONSTRAINT ck_fae_transfer_target CHECK((event_type='TRANSFER' AND target_warehouse_id IS NOT NULL) OR (event_type<>'TRANSFER' AND target_warehouse_id IS NULL))
);
CREATE UNIQUE INDEX uq_fae_acquisition_once ON fixed_asset_events(tenant_id,company_id,asset_id) WHERE event_type='ACQUISITION';
CREATE INDEX ix_fixed_assets_status ON fixed_assets(tenant_id,company_id,asset_status,asset_code);
CREATE INDEX ix_fae_asset_date ON fixed_asset_events(tenant_id,company_id,asset_id,event_date,created_at);

ALTER TABLE fixed_asset_account_mappings ENABLE ROW LEVEL SECURITY;
ALTER TABLE fixed_assets ENABLE ROW LEVEL SECURITY;
ALTER TABLE fixed_asset_events ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_fixed_asset_mapping ON fixed_asset_account_mappings USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
CREATE POLICY tenant_fixed_assets ON fixed_assets USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
CREATE POLICY tenant_fixed_asset_events ON fixed_asset_events USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);

CREATE OR REPLACE FUNCTION guard_fixed_asset_master()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF current_setting('app.fixed_asset_posting',true) IS DISTINCT FROM 'on' THEN
  RAISE EXCEPTION 'Fixed asset master changes require the authorized lifecycle workflow';
 END IF;
 IF TG_OP='DELETE' THEN RAISE EXCEPTION 'Fixed asset master records cannot be deleted'; END IF;
 IF TG_OP='UPDATE' AND (NEW.tenant_id,NEW.company_id,NEW.asset_code,NEW.asset_name,NEW.acquisition_date,NEW.acquisition_cost,NEW.residual_value,NEW.useful_life_months,NEW.created_by)
  IS DISTINCT FROM (OLD.tenant_id,OLD.company_id,OLD.asset_code,OLD.asset_name,OLD.acquisition_date,OLD.acquisition_cost,OLD.residual_value,OLD.useful_life_months,OLD.created_by) THEN
  RAISE EXCEPTION 'Fixed asset identity and acquisition values are immutable';
 END IF;
 IF TG_OP='UPDATE' AND OLD.asset_status='DISPOSED' AND NEW.asset_status<>'DISPOSED' THEN RAISE EXCEPTION 'Disposed fixed assets cannot be reactivated'; END IF;
 IF TG_OP='UPDATE' AND OLD.warehouse_id IS DISTINCT FROM NEW.warehouse_id AND NOT EXISTS(SELECT 1 FROM fixed_asset_events WHERE tenant_id=OLD.tenant_id AND company_id=OLD.company_id AND asset_id=OLD.id AND event_type='TRANSFER' AND target_warehouse_id=NEW.warehouse_id) THEN RAISE EXCEPTION 'Warehouse changes require a matching transfer event'; END IF;
 IF TG_OP='UPDATE' AND OLD.asset_status='ACTIVE' AND NEW.asset_status='DISPOSED' AND NOT EXISTS(SELECT 1 FROM fixed_asset_events WHERE tenant_id=OLD.tenant_id AND company_id=OLD.company_id AND asset_id=OLD.id AND event_type='DISPOSAL') THEN RAISE EXCEPTION 'Disposal status requires a disposal event'; END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_fixed_asset_master_guard BEFORE INSERT OR UPDATE OR DELETE ON fixed_assets FOR EACH ROW EXECUTE FUNCTION guard_fixed_asset_master();

CREATE OR REPLACE FUNCTION guard_fixed_asset_event_insert()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE status varchar(12); acquisition_cost numeric(28,8);
BEGIN
 IF TG_OP<>'INSERT' OR current_setting('app.fixed_asset_posting',true) IS DISTINCT FROM 'on' THEN
  RAISE EXCEPTION 'Fixed asset events are append-only and require the authorized lifecycle workflow';
 END IF;
 SELECT fa.asset_status,fa.acquisition_cost INTO status,acquisition_cost FROM fixed_assets fa WHERE fa.tenant_id=NEW.tenant_id AND fa.company_id=NEW.company_id AND fa.id=NEW.asset_id FOR UPDATE;
 IF status IS DISTINCT FROM 'ACTIVE' AND NEW.event_type<>'ACQUISITION' THEN
  RAISE EXCEPTION 'Only active fixed assets can receive lifecycle events';
 END IF;
 IF NEW.event_type='ACQUISITION' AND NEW.amount IS DISTINCT FROM acquisition_cost THEN RAISE EXCEPTION 'Acquisition event must match the fixed asset acquisition cost'; END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_fixed_asset_event_guard BEFORE INSERT OR UPDATE OR DELETE ON fixed_asset_events FOR EACH ROW EXECUTE FUNCTION guard_fixed_asset_event_insert();

CREATE OR REPLACE FUNCTION guard_fixed_asset_mapping()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE cls varchar(12); detail varchar(10); normal varchar(6); aid uuid; expected varchar(12); expected_balance varchar(6);
BEGIN
 FOREACH aid IN ARRAY ARRAY[NEW.asset_account_id,NEW.accumulated_depreciation_account_id,NEW.depreciation_expense_account_id,NEW.impairment_allowance_account_id,NEW.impairment_expense_account_id,NEW.disposal_gain_account_id,NEW.disposal_loss_account_id]
 LOOP
  expected:=CASE
   WHEN aid IN(NEW.asset_account_id,NEW.accumulated_depreciation_account_id,NEW.impairment_allowance_account_id) THEN 'ASSET'
   WHEN aid=NEW.depreciation_expense_account_id OR aid=NEW.impairment_expense_account_id OR aid=NEW.disposal_loss_account_id THEN 'EXPENSE'
   ELSE 'REVENUE' END;
  expected_balance:=CASE WHEN aid IN(NEW.accumulated_depreciation_account_id,NEW.impairment_allowance_account_id,NEW.disposal_gain_account_id) THEN 'CREDIT' ELSE 'DEBIT' END;
  SELECT account_class,detail_mode,normal_balance INTO cls,detail,normal FROM accounts
   WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id AND id=aid AND is_active AND is_postable;
  IF cls IS DISTINCT FROM expected OR detail IS DISTINCT FROM 'NONE' OR normal IS DISTINCT FROM expected_balance THEN
   RAISE EXCEPTION 'Fixed asset mappings require active postable accounts of the correct class with no mandatory detail';
  END IF;
 END LOOP;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_fixed_asset_mapping_guard BEFORE INSERT OR UPDATE ON fixed_asset_account_mappings FOR EACH ROW EXECUTE FUNCTION guard_fixed_asset_mapping();

ALTER TABLE journal_entries ADD COLUMN source_fixed_asset_event_id uuid;
ALTER TABLE journal_entries ADD CONSTRAINT fk_journal_source_fixed_asset_event
 FOREIGN KEY(tenant_id,company_id,source_fixed_asset_event_id) REFERENCES fixed_asset_events(tenant_id,company_id,id);
ALTER TABLE journal_entries DROP CONSTRAINT ck_journal_single_source_origin;
ALTER TABLE journal_entries ADD CONSTRAINT ck_journal_single_source_origin
 CHECK(num_nonnulls(source_invoice_id,source_invoice_settlement_id,source_treasury_instrument_id,source_bank_statement_line_id,source_inventory_document_id,source_fixed_asset_event_id)<=1);
CREATE OR REPLACE FUNCTION guard_journal_source_origin_immutable()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF (NEW.source_invoice_id,NEW.source_invoice_settlement_id,NEW.source_treasury_instrument_id,NEW.source_bank_statement_line_id,NEW.source_inventory_document_id,NEW.source_fixed_asset_event_id)
  IS DISTINCT FROM
    (OLD.source_invoice_id,OLD.source_invoice_settlement_id,OLD.source_treasury_instrument_id,OLD.source_bank_statement_line_id,OLD.source_inventory_document_id,OLD.source_fixed_asset_event_id)
 THEN RAISE EXCEPTION 'Journal source-document provenance is immutable'; END IF;
 RETURN NEW;
END $$;
CREATE UNIQUE INDEX uq_journal_source_fixed_asset_event ON journal_entries(tenant_id,company_id,source_fixed_asset_event_id) WHERE source_fixed_asset_event_id IS NOT NULL;

INSERT INTO authorization_permissions(permission_code,description) VALUES
 ('FIXED_ASSETS_READ','مشاهده دفتر دارایی‌های ثابت و استهلاک'),
 ('FIXED_ASSETS_MANAGE','ثبت دارایی و عملیات چرخه عمر')
 ON CONFLICT(permission_code) DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code)
 SELECT 'FINANCE_ADMIN',permission_code FROM authorization_permissions WHERE permission_code IN('FIXED_ASSETS_READ','FIXED_ASSETS_MANAGE') ON CONFLICT DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code) VALUES
 ('FINANCE_VIEWER','FIXED_ASSETS_READ'),('FINANCE_ACCOUNTANT','FIXED_ASSETS_READ'),('FINANCE_ACCOUNTANT','FIXED_ASSETS_MANAGE')
 ON CONFLICT DO NOTHING;
COMMIT;

-- Inventory masters, immutable stock ledger and atomic accounting-draft provenance.
BEGIN;

CREATE TABLE inventory_warehouses (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL,
 warehouse_code varchar(40) NOT NULL, warehouse_name varchar(180) NOT NULL,
 address varchar(500) NOT NULL DEFAULT '', manager_name varchar(160) NOT NULL DEFAULT '',
 is_active boolean NOT NULL DEFAULT true, created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_inventory_warehouse_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT uq_inventory_warehouse_tenant_company_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_inventory_warehouse_code UNIQUE(tenant_id,company_id,warehouse_code),
 CONSTRAINT ck_inventory_warehouse_code CHECK(length(btrim(warehouse_code))>0),
 CONSTRAINT ck_inventory_warehouse_name CHECK(length(btrim(warehouse_name))>0)
);

CREATE TABLE inventory_items (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL,
 item_code varchar(60) NOT NULL, item_name varchar(220) NOT NULL,
 unit_code varchar(24) NOT NULL DEFAULT 'عدد', barcode varchar(80),
 category varchar(100) NOT NULL DEFAULT '', minimum_quantity numeric(28,8) NOT NULL DEFAULT 0,
 is_active boolean NOT NULL DEFAULT true, created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_inventory_item_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT uq_inventory_item_tenant_company_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_inventory_item_code UNIQUE(tenant_id,company_id,item_code),
 CONSTRAINT ck_inventory_item_minimum CHECK(minimum_quantity>=0),
 CONSTRAINT ck_inventory_item_code CHECK(length(btrim(item_code))>0),
 CONSTRAINT ck_inventory_item_name CHECK(length(btrim(item_name))>0)
);

CREATE TABLE inventory_account_mappings (
 tenant_id uuid NOT NULL, company_id uuid NOT NULL,
 inventory_asset_account_id uuid NOT NULL, receipt_clearing_account_id uuid NOT NULL,
 issue_expense_account_id uuid NOT NULL, updated_by uuid NOT NULL, updated_at timestamptz NOT NULL DEFAULT now(),
 PRIMARY KEY(tenant_id,company_id),
 CONSTRAINT fk_inventory_mapping_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT fk_inventory_mapping_asset FOREIGN KEY(tenant_id,company_id,inventory_asset_account_id) REFERENCES accounts(tenant_id,company_id,id),
 CONSTRAINT fk_inventory_mapping_receipt FOREIGN KEY(tenant_id,company_id,receipt_clearing_account_id) REFERENCES accounts(tenant_id,company_id,id),
 CONSTRAINT fk_inventory_mapping_expense FOREIGN KEY(tenant_id,company_id,issue_expense_account_id) REFERENCES accounts(tenant_id,company_id,id),
 CONSTRAINT ck_inventory_mapping_distinct CHECK(inventory_asset_account_id<>receipt_clearing_account_id AND inventory_asset_account_id<>issue_expense_account_id AND receipt_clearing_account_id<>issue_expense_account_id)
);

CREATE TABLE inventory_documents (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL,
 document_number varchar(60) NOT NULL, document_type varchar(12) NOT NULL,
 document_date date NOT NULL, warehouse_id uuid NOT NULL, destination_warehouse_id uuid,
 document_status varchar(12) NOT NULL DEFAULT 'DRAFT', description varchar(500) NOT NULL DEFAULT '',
 created_by uuid NOT NULL, created_at timestamptz NOT NULL DEFAULT now(),
 posted_by uuid, posted_at timestamptz, journal_entry_id uuid,
 CONSTRAINT fk_inventory_document_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT fk_inventory_document_warehouse FOREIGN KEY(tenant_id,company_id,warehouse_id) REFERENCES inventory_warehouses(tenant_id,company_id,id),
 CONSTRAINT fk_inventory_document_destination FOREIGN KEY(tenant_id,company_id,destination_warehouse_id) REFERENCES inventory_warehouses(tenant_id,company_id,id),
 CONSTRAINT uq_inventory_document_tenant_company_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_inventory_document_number UNIQUE(tenant_id,company_id,document_number),
 CONSTRAINT fk_inventory_document_journal FOREIGN KEY(tenant_id,company_id,journal_entry_id) REFERENCES journal_entries(tenant_id,company_id,id),
 CONSTRAINT ck_inventory_document_type CHECK(document_type IN('RECEIPT','ISSUE','TRANSFER')),
 CONSTRAINT ck_inventory_document_status CHECK(document_status IN('DRAFT','POSTED')),
 CONSTRAINT ck_inventory_document_transfer CHECK((document_type='TRANSFER' AND destination_warehouse_id IS NOT NULL AND destination_warehouse_id<>warehouse_id) OR (document_type<>'TRANSFER' AND destination_warehouse_id IS NULL)),
 CONSTRAINT ck_inventory_document_post_metadata CHECK((document_status='DRAFT' AND posted_by IS NULL AND posted_at IS NULL AND journal_entry_id IS NULL) OR (document_status='POSTED' AND posted_by IS NOT NULL AND posted_at IS NOT NULL AND ((document_type='TRANSFER' AND journal_entry_id IS NULL) OR (document_type<>'TRANSFER' AND journal_entry_id IS NOT NULL))))
);

CREATE TABLE inventory_document_lines (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL, document_id uuid NOT NULL,
 line_number integer NOT NULL, item_id uuid NOT NULL,
 quantity numeric(28,8) NOT NULL, unit_cost numeric(28,8) NOT NULL DEFAULT 0,
 CONSTRAINT fk_inventory_line_document FOREIGN KEY(tenant_id,company_id,document_id) REFERENCES inventory_documents(tenant_id,company_id,id),
 CONSTRAINT fk_inventory_line_item FOREIGN KEY(tenant_id,company_id,item_id) REFERENCES inventory_items(tenant_id,company_id,id),
 CONSTRAINT uq_inventory_line_number UNIQUE(tenant_id,company_id,document_id,line_number),
 CONSTRAINT uq_inventory_line_tenant_company_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT ck_inventory_line_quantity CHECK(quantity>0),
 CONSTRAINT ck_inventory_line_cost CHECK(unit_cost>=0)
);

CREATE TABLE inventory_stock_balances (
 tenant_id uuid NOT NULL, company_id uuid NOT NULL, warehouse_id uuid NOT NULL, item_id uuid NOT NULL,
 quantity numeric(28,8) NOT NULL DEFAULT 0, average_unit_cost numeric(28,8) NOT NULL DEFAULT 0,
 updated_at timestamptz NOT NULL DEFAULT now(),
 PRIMARY KEY(tenant_id,company_id,warehouse_id,item_id),
 CONSTRAINT fk_inventory_balance_warehouse FOREIGN KEY(tenant_id,company_id,warehouse_id) REFERENCES inventory_warehouses(tenant_id,company_id,id),
 CONSTRAINT fk_inventory_balance_item FOREIGN KEY(tenant_id,company_id,item_id) REFERENCES inventory_items(tenant_id,company_id,id),
 CONSTRAINT ck_inventory_balance_nonnegative CHECK(quantity>=0 AND average_unit_cost>=0)
);

CREATE TABLE inventory_stock_ledger (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL, warehouse_id uuid NOT NULL, item_id uuid NOT NULL,
 document_id uuid NOT NULL, document_line_id uuid NOT NULL,
 movement_type varchar(12) NOT NULL, quantity_delta numeric(28,8) NOT NULL,
 unit_cost numeric(28,8) NOT NULL, total_cost numeric(28,8) NOT NULL,
 created_by uuid NOT NULL, created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_inventory_ledger_warehouse FOREIGN KEY(tenant_id,company_id,warehouse_id) REFERENCES inventory_warehouses(tenant_id,company_id,id),
 CONSTRAINT fk_inventory_ledger_item FOREIGN KEY(tenant_id,company_id,item_id) REFERENCES inventory_items(tenant_id,company_id,id),
 CONSTRAINT fk_inventory_ledger_document FOREIGN KEY(tenant_id,company_id,document_id) REFERENCES inventory_documents(tenant_id,company_id,id),
 CONSTRAINT fk_inventory_ledger_line FOREIGN KEY(tenant_id,company_id,document_line_id) REFERENCES inventory_document_lines(tenant_id,company_id,id),
 CONSTRAINT uq_inventory_ledger_effect UNIQUE(tenant_id,company_id,document_line_id,warehouse_id),
 CONSTRAINT ck_inventory_ledger_type CHECK(movement_type IN('RECEIPT','ISSUE','TRANSFER_IN','TRANSFER_OUT')),
 CONSTRAINT ck_inventory_ledger_delta CHECK(quantity_delta<>0),
 CONSTRAINT ck_inventory_ledger_cost CHECK(unit_cost>=0 AND total_cost>=0)
);
CREATE INDEX ix_inventory_stock_ledger_item_date ON inventory_stock_ledger(tenant_id,company_id,item_id,created_at);
CREATE INDEX ix_inventory_documents_date ON inventory_documents(tenant_id,company_id,document_date DESC);

ALTER TABLE inventory_warehouses ENABLE ROW LEVEL SECURITY;
ALTER TABLE inventory_items ENABLE ROW LEVEL SECURITY;
ALTER TABLE inventory_account_mappings ENABLE ROW LEVEL SECURITY;
ALTER TABLE inventory_documents ENABLE ROW LEVEL SECURITY;
ALTER TABLE inventory_document_lines ENABLE ROW LEVEL SECURITY;
ALTER TABLE inventory_stock_balances ENABLE ROW LEVEL SECURITY;
ALTER TABLE inventory_stock_ledger ENABLE ROW LEVEL SECURITY;

CREATE POLICY tenant_inventory_warehouses ON inventory_warehouses USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
CREATE POLICY tenant_inventory_items ON inventory_items USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
CREATE POLICY tenant_inventory_mapping ON inventory_account_mappings USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
CREATE POLICY tenant_inventory_documents ON inventory_documents USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
CREATE POLICY tenant_inventory_lines ON inventory_document_lines USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
CREATE POLICY tenant_inventory_balances ON inventory_stock_balances USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
CREATE POLICY tenant_inventory_ledger ON inventory_stock_ledger USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);

CREATE OR REPLACE FUNCTION guard_inventory_document_mutation()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP='DELETE' THEN
  IF OLD.document_status<>'DRAFT' THEN RAISE EXCEPTION 'Posted inventory documents are immutable'; END IF;
  RETURN OLD;
 END IF;
 IF OLD.document_status='POSTED' THEN RAISE EXCEPTION 'Posted inventory documents are immutable'; END IF;
 IF NEW.document_status NOT IN('DRAFT','POSTED') THEN RAISE EXCEPTION 'Invalid inventory document status'; END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_inventory_document_immutable BEFORE UPDATE OR DELETE ON inventory_documents FOR EACH ROW EXECUTE FUNCTION guard_inventory_document_mutation();

CREATE OR REPLACE FUNCTION guard_inventory_document_line_mutation()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE status varchar(12); t uuid; c uuid; d uuid;
BEGIN
 IF TG_OP='DELETE' THEN t:=OLD.tenant_id;c:=OLD.company_id;d:=OLD.document_id;
 ELSE t:=NEW.tenant_id;c:=NEW.company_id;d:=NEW.document_id; END IF;
 SELECT document_status INTO status FROM inventory_documents WHERE tenant_id=t AND company_id=c AND id=d FOR UPDATE;
 IF NOT FOUND OR status<>'DRAFT' THEN RAISE EXCEPTION 'Inventory lines can only change while the document is draft'; END IF;
 IF TG_OP='DELETE' THEN RETURN OLD; END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_inventory_line_mutation BEFORE INSERT OR UPDATE OR DELETE ON inventory_document_lines FOR EACH ROW EXECUTE FUNCTION guard_inventory_document_line_mutation();

CREATE OR REPLACE FUNCTION reject_inventory_ledger_mutation()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN RAISE EXCEPTION 'Inventory stock ledger is append-only'; END $$;
CREATE TRIGGER trg_inventory_ledger_append_only BEFORE UPDATE OR DELETE ON inventory_stock_ledger FOR EACH ROW EXECUTE FUNCTION reject_inventory_ledger_mutation();

ALTER TABLE journal_entries ADD COLUMN source_inventory_document_id uuid;
ALTER TABLE journal_entries ADD CONSTRAINT fk_journal_source_inventory_document
 FOREIGN KEY(tenant_id,company_id,source_inventory_document_id) REFERENCES inventory_documents(tenant_id,company_id,id);
ALTER TABLE journal_entries DROP CONSTRAINT ck_journal_single_source_origin;
ALTER TABLE journal_entries ADD CONSTRAINT ck_journal_single_source_origin
 CHECK(num_nonnulls(source_invoice_id,source_invoice_settlement_id,source_treasury_instrument_id,source_bank_statement_line_id,source_inventory_document_id)<=1);
CREATE OR REPLACE FUNCTION guard_journal_source_origin_immutable()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF (NEW.source_invoice_id,NEW.source_invoice_settlement_id,NEW.source_treasury_instrument_id,NEW.source_bank_statement_line_id,NEW.source_inventory_document_id)
    IS DISTINCT FROM
    (OLD.source_invoice_id,OLD.source_invoice_settlement_id,OLD.source_treasury_instrument_id,OLD.source_bank_statement_line_id,OLD.source_inventory_document_id)
 THEN RAISE EXCEPTION 'Journal source-document provenance is immutable'; END IF;
 RETURN NEW;
END $$;
CREATE UNIQUE INDEX uq_journal_source_inventory_document ON journal_entries(tenant_id,company_id,source_inventory_document_id) WHERE source_inventory_document_id IS NOT NULL;

INSERT INTO authorization_permissions(permission_code,description) VALUES
 ('INVENTORY_READ','مشاهده انبار، کالا و گردش موجودی'),
 ('INVENTORY_MANAGE','مدیریت کالا، اسناد انبار و ثبت گردش موجودی')
 ON CONFLICT(permission_code) DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code)
 SELECT 'FINANCE_ADMIN',permission_code FROM authorization_permissions WHERE permission_code IN('INVENTORY_READ','INVENTORY_MANAGE')
 ON CONFLICT DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code) VALUES
 ('FINANCE_VIEWER','INVENTORY_READ'),('FINANCE_ACCOUNTANT','INVENTORY_READ'),('FINANCE_ACCOUNTANT','INVENTORY_MANAGE')
 ON CONFLICT DO NOTHING;

COMMIT;

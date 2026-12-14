BEGIN;

INSERT INTO authorization_permissions(permission_code,description) VALUES
 ('INVENTORY_READ','مشاهده کالاها، انبارها، موجودی و گردش انبار'),
 ('INVENTORY_MANAGE','مدیریت کالاها و انبارها'),
 ('INVENTORY_DOCUMENTS_CREATE','ایجاد پیش‌نویس اسناد انبار'),
 ('INVENTORY_DOCUMENTS_POST','ثبت قطعی اسناد در دفتر گردش انبار')
ON CONFLICT(permission_code) DO NOTHING;

INSERT INTO role_permissions(role_code,permission_code)
SELECT 'FINANCE_ADMIN',permission_code FROM authorization_permissions
WHERE permission_code IN ('INVENTORY_READ','INVENTORY_MANAGE','INVENTORY_DOCUMENTS_CREATE','INVENTORY_DOCUMENTS_POST')
ON CONFLICT DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code) VALUES
 ('FINANCE_VIEWER','INVENTORY_READ'),
 ('FINANCE_ACCOUNTANT','INVENTORY_READ'),
 ('FINANCE_ACCOUNTANT','INVENTORY_MANAGE'),
 ('FINANCE_ACCOUNTANT','INVENTORY_DOCUMENTS_CREATE'),
 ('FINANCE_ACCOUNTANT','INVENTORY_DOCUMENTS_POST')
ON CONFLICT DO NOTHING;

CREATE TABLE inventory_warehouses(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL,
 warehouse_code varchar(40) NOT NULL, warehouse_name varchar(160) NOT NULL,
 address varchar(500) NOT NULL DEFAULT '', is_active boolean NOT NULL DEFAULT true,
 created_by uuid NOT NULL, created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_inventory_warehouse_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT uq_inventory_warehouse_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_inventory_warehouse_code UNIQUE(tenant_id,company_id,warehouse_code),
 CONSTRAINT ck_inventory_warehouse_code CHECK(length(btrim(warehouse_code)) BETWEEN 1 AND 40),
 CONSTRAINT ck_inventory_warehouse_name CHECK(length(btrim(warehouse_name)) BETWEEN 1 AND 160)
);

CREATE TABLE inventory_items(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL,
 item_code varchar(60) NOT NULL, item_name varchar(200) NOT NULL,
 unit_code varchar(24) NOT NULL, barcode varchar(80) NOT NULL DEFAULT '',
 category varchar(100) NOT NULL DEFAULT '', is_active boolean NOT NULL DEFAULT true,
 created_by uuid NOT NULL, created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_inventory_item_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT uq_inventory_item_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_inventory_item_code UNIQUE(tenant_id,company_id,item_code),
 CONSTRAINT ck_inventory_item_code CHECK(length(btrim(item_code)) BETWEEN 1 AND 60),
 CONSTRAINT ck_inventory_item_name CHECK(length(btrim(item_name)) BETWEEN 1 AND 200),
 CONSTRAINT ck_inventory_item_unit CHECK(length(btrim(unit_code)) BETWEEN 1 AND 24)
);
CREATE UNIQUE INDEX uq_inventory_item_barcode ON inventory_items(tenant_id,company_id,barcode) WHERE barcode<>'';

CREATE TABLE inventory_documents(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL,
 document_number varchar(60) NOT NULL,
 document_type varchar(12) NOT NULL,
 document_date date NOT NULL,
 source_warehouse_id uuid NOT NULL,
 destination_warehouse_id uuid NULL,
 document_status varchar(10) NOT NULL DEFAULT 'DRAFT',
 description varchar(500) NOT NULL DEFAULT '',
 created_by uuid NOT NULL, created_at timestamptz NOT NULL DEFAULT now(),
 posted_by uuid NULL, posted_at timestamptz NULL,
 CONSTRAINT fk_inventory_document_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT fk_inventory_document_source_warehouse FOREIGN KEY(tenant_id,company_id,source_warehouse_id) REFERENCES inventory_warehouses(tenant_id,company_id,id),
 CONSTRAINT fk_inventory_document_destination_warehouse FOREIGN KEY(tenant_id,company_id,destination_warehouse_id) REFERENCES inventory_warehouses(tenant_id,company_id,id),
 CONSTRAINT uq_inventory_document_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_inventory_document_number UNIQUE(tenant_id,company_id,document_number),
 CONSTRAINT ck_inventory_document_type CHECK(document_type IN ('RECEIPT','ISSUE','TRANSFER')),
 CONSTRAINT ck_inventory_document_status CHECK(document_status IN ('DRAFT','POSTED')),
 CONSTRAINT ck_inventory_document_transfer CHECK((document_type='TRANSFER' AND destination_warehouse_id IS NOT NULL AND destination_warehouse_id<>source_warehouse_id) OR (document_type<>'TRANSFER' AND destination_warehouse_id IS NULL)),
 CONSTRAINT ck_inventory_document_posting CHECK((document_status='DRAFT' AND posted_by IS NULL AND posted_at IS NULL) OR (document_status='POSTED' AND posted_by IS NOT NULL AND posted_at IS NOT NULL))
);
CREATE INDEX ix_inventory_documents_date ON inventory_documents(tenant_id,company_id,document_date DESC);

CREATE TABLE inventory_document_lines(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL, document_id uuid NOT NULL,
 line_number integer NOT NULL, item_id uuid NOT NULL,
 quantity numeric(18,6) NOT NULL, unit_cost numeric(28,8) NOT NULL DEFAULT 0,
 CONSTRAINT fk_inventory_line_document FOREIGN KEY(tenant_id,company_id,document_id) REFERENCES inventory_documents(tenant_id,company_id,id),
 CONSTRAINT fk_inventory_line_item FOREIGN KEY(tenant_id,company_id,item_id) REFERENCES inventory_items(tenant_id,company_id,id),
 CONSTRAINT uq_inventory_line_number UNIQUE(tenant_id,company_id,document_id,line_number),
 CONSTRAINT uq_inventory_document_line_id UNIQUE(tenant_id,company_id,document_id,id),
 CONSTRAINT ck_inventory_line_number CHECK(line_number>0),
 CONSTRAINT ck_inventory_line_values CHECK(quantity>0 AND unit_cost>=0)
);
CREATE INDEX ix_inventory_lines_document ON inventory_document_lines(tenant_id,company_id,document_id,line_number);

CREATE TABLE inventory_stock_balances(
 tenant_id uuid NOT NULL, company_id uuid NOT NULL, warehouse_id uuid NOT NULL, item_id uuid NOT NULL,
 quantity numeric(28,8) NOT NULL DEFAULT 0, average_unit_cost numeric(28,8) NOT NULL DEFAULT 0,
 updated_at timestamptz NOT NULL DEFAULT now(),
 PRIMARY KEY(tenant_id,company_id,warehouse_id,item_id),
 CONSTRAINT fk_inventory_balance_warehouse FOREIGN KEY(tenant_id,company_id,warehouse_id) REFERENCES inventory_warehouses(tenant_id,company_id,id),
 CONSTRAINT fk_inventory_balance_item FOREIGN KEY(tenant_id,company_id,item_id) REFERENCES inventory_items(tenant_id,company_id,id),
 CONSTRAINT ck_inventory_balance_values CHECK(quantity>=0 AND average_unit_cost>=0)
);

CREATE TABLE inventory_stock_movements(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL, warehouse_id uuid NOT NULL, item_id uuid NOT NULL,
 document_id uuid NOT NULL, document_line_id uuid NOT NULL,
 movement_type varchar(12) NOT NULL, quantity_delta numeric(28,8) NOT NULL,
 unit_cost numeric(28,8) NOT NULL, extended_cost numeric(28,8) NOT NULL,
 occurred_at timestamptz NOT NULL DEFAULT now(), created_by uuid NOT NULL,
 CONSTRAINT fk_inventory_movement_warehouse FOREIGN KEY(tenant_id,company_id,warehouse_id) REFERENCES inventory_warehouses(tenant_id,company_id,id),
 CONSTRAINT fk_inventory_movement_item FOREIGN KEY(tenant_id,company_id,item_id) REFERENCES inventory_items(tenant_id,company_id,id),
 CONSTRAINT fk_inventory_movement_document FOREIGN KEY(tenant_id,company_id,document_id) REFERENCES inventory_documents(tenant_id,company_id,id),
 CONSTRAINT fk_inventory_movement_line FOREIGN KEY(tenant_id,company_id,document_id,document_line_id) REFERENCES inventory_document_lines(tenant_id,company_id,document_id,id),
 CONSTRAINT ck_inventory_movement_type CHECK(movement_type IN ('RECEIPT','ISSUE','TRANSFER_IN','TRANSFER_OUT')),
 CONSTRAINT ck_inventory_movement_values CHECK(quantity_delta<>0 AND unit_cost>=0 AND extended_cost>=0),
 CONSTRAINT ck_inventory_movement_direction CHECK((movement_type IN ('RECEIPT','TRANSFER_IN') AND quantity_delta>0) OR (movement_type IN ('ISSUE','TRANSFER_OUT') AND quantity_delta<0))
);
CREATE INDEX ix_inventory_movements_item_date ON inventory_stock_movements(tenant_id,company_id,item_id,occurred_at);
CREATE INDEX ix_inventory_movements_document ON inventory_stock_movements(tenant_id,company_id,document_id);

DO $$
DECLARE t text;
BEGIN
 FOREACH t IN ARRAY ARRAY['inventory_warehouses','inventory_items','inventory_documents','inventory_document_lines','inventory_stock_balances','inventory_stock_movements'] LOOP
  EXECUTE format('ALTER TABLE %I ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('CREATE POLICY %I ON %I USING(tenant_id=nullif(current_setting(''app.tenant_id'',true),'''')::uuid) WITH CHECK(tenant_id=nullif(current_setting(''app.tenant_id'',true),'''')::uuid)','tenant_isolation_'||t,t);
 END LOOP;
END $$;

CREATE OR REPLACE FUNCTION guard_inventory_document_mutation()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP='DELETE' THEN
  IF OLD.document_status='POSTED' THEN RAISE EXCEPTION 'Posted inventory documents are immutable'; END IF;
  RETURN OLD;
 END IF;
 IF OLD.document_status='POSTED' THEN RAISE EXCEPTION 'Posted inventory documents are immutable'; END IF;
 IF NEW.document_status<>OLD.document_status AND NOT(OLD.document_status='DRAFT' AND NEW.document_status='POSTED') THEN
  RAISE EXCEPTION 'Invalid inventory document state transition';
 END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_inventory_document_guard BEFORE UPDATE OR DELETE ON inventory_documents
 FOR EACH ROW EXECUTE FUNCTION guard_inventory_document_mutation();

CREATE OR REPLACE FUNCTION guard_inventory_document_line_mutation()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE doc_status text; t uuid; c uuid; d uuid;
BEGIN
 t:=coalesce(NEW.tenant_id,OLD.tenant_id); c:=coalesce(NEW.company_id,OLD.company_id); d:=coalesce(NEW.document_id,OLD.document_id);
 SELECT document_status INTO doc_status FROM inventory_documents WHERE tenant_id=t AND company_id=c AND id=d;
 IF doc_status='POSTED' THEN RAISE EXCEPTION 'Lines of posted inventory documents are immutable'; END IF;
 IF TG_OP='DELETE' THEN RETURN OLD; END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_inventory_document_line_guard BEFORE INSERT OR UPDATE OR DELETE ON inventory_document_lines
 FOR EACH ROW EXECUTE FUNCTION guard_inventory_document_line_mutation();

CREATE OR REPLACE FUNCTION reject_inventory_movement_mutation()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN RAISE EXCEPTION 'Inventory stock movements are append-only'; END $$;
CREATE TRIGGER trg_inventory_movement_append_only BEFORE UPDATE OR DELETE ON inventory_stock_movements
 FOR EACH ROW EXECUTE FUNCTION reject_inventory_movement_mutation();

COMMIT;

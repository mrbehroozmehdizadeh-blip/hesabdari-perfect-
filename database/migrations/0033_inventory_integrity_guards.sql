-- Database-enforced inventory posting context, account mapping and source-line integrity.
BEGIN;
ALTER TABLE inventory_document_lines
 ADD CONSTRAINT uq_inventory_line_document_identity UNIQUE(tenant_id,company_id,document_id,id);
ALTER TABLE inventory_stock_ledger DROP CONSTRAINT fk_inventory_ledger_line;
ALTER TABLE inventory_stock_ledger
 ADD CONSTRAINT fk_inventory_ledger_line_document
 FOREIGN KEY(tenant_id,company_id,document_id,document_line_id)
 REFERENCES inventory_document_lines(tenant_id,company_id,document_id,id);
ALTER TABLE inventory_stock_ledger
 ADD CONSTRAINT ck_inventory_ledger_direction
 CHECK((movement_type IN('RECEIPT','TRANSFER_IN') AND quantity_delta>0)
    OR (movement_type IN('ISSUE','TRANSFER_OUT') AND quantity_delta<0));

CREATE OR REPLACE FUNCTION guard_inventory_balance_mutation()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF current_setting('app.inventory_posting',true) IS DISTINCT FROM 'on' THEN
  RAISE EXCEPTION 'Inventory balances can only change through the authorized posting workflow';
 END IF;
 IF TG_OP='DELETE' THEN RAISE EXCEPTION 'Inventory balance rows cannot be deleted'; END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_inventory_balance_workflow
 BEFORE INSERT OR UPDATE OR DELETE ON inventory_stock_balances
 FOR EACH ROW EXECUTE FUNCTION guard_inventory_balance_mutation();

CREATE OR REPLACE FUNCTION guard_inventory_ledger_insert()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE doc_status varchar(12); source_item uuid;
BEGIN
 IF TG_OP<>'INSERT' OR current_setting('app.inventory_posting',true) IS DISTINCT FROM 'on' THEN
  RAISE EXCEPTION 'Inventory ledger writes require the authorized posting workflow';
 END IF;
 SELECT document_status INTO doc_status FROM inventory_documents
  WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id AND id=NEW.document_id FOR UPDATE;
 SELECT item_id INTO source_item FROM inventory_document_lines
  WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id AND document_id=NEW.document_id AND id=NEW.document_line_id;
 IF doc_status IS DISTINCT FROM 'DRAFT' OR source_item IS DISTINCT FROM NEW.item_id THEN
  RAISE EXCEPTION 'Inventory ledger movement must match a draft source document line';
 END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_inventory_ledger_workflow
 BEFORE INSERT ON inventory_stock_ledger
 FOR EACH ROW EXECUTE FUNCTION guard_inventory_ledger_insert();

CREATE OR REPLACE FUNCTION guard_inventory_account_mapping()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE asset_class varchar(12); clearing_class varchar(12); expense_class varchar(12);
        asset_detail varchar(10); clearing_detail varchar(10); expense_detail varchar(10);
BEGIN
 SELECT account_class,detail_mode INTO asset_class,asset_detail FROM accounts
  WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id AND id=NEW.inventory_asset_account_id AND is_active AND is_postable;
 SELECT account_class,detail_mode INTO clearing_class,clearing_detail FROM accounts
  WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id AND id=NEW.receipt_clearing_account_id AND is_active AND is_postable;
 SELECT account_class,detail_mode INTO expense_class,expense_detail FROM accounts
  WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id AND id=NEW.issue_expense_account_id AND is_active AND is_postable;
 IF asset_class IS DISTINCT FROM 'ASSET' OR clearing_class IS DISTINCT FROM 'LIABILITY' OR expense_class IS DISTINCT FROM 'EXPENSE'
    OR asset_detail IS DISTINCT FROM 'NONE' OR clearing_detail IS DISTINCT FROM 'NONE' OR expense_detail IS DISTINCT FROM 'NONE' THEN
  RAISE EXCEPTION 'Inventory mapping requires active postable accounts of the correct class with no mandatory detail dimension';
 END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_inventory_account_mapping_guard
 BEFORE INSERT OR UPDATE ON inventory_account_mappings
 FOR EACH ROW EXECUTE FUNCTION guard_inventory_account_mapping();
COMMIT;

BEGIN;

ALTER TABLE journal_entries ADD COLUMN source_inventory_document_id uuid NULL;
ALTER TABLE journal_entries ADD CONSTRAINT fk_journal_source_inventory_document
 FOREIGN KEY(tenant_id,company_id,source_inventory_document_id)
 REFERENCES inventory_documents(tenant_id,company_id,id);

ALTER TABLE journal_entries DROP CONSTRAINT ck_journal_single_source_origin;
ALTER TABLE journal_entries ADD CONSTRAINT ck_journal_single_source_origin
 CHECK(num_nonnulls(source_invoice_id,source_invoice_settlement_id,
  source_treasury_instrument_id,source_bank_statement_line_id,source_inventory_document_id)<=1);
CREATE UNIQUE INDEX uq_journal_source_inventory_document
 ON journal_entries(tenant_id,company_id,source_inventory_document_id)
 WHERE source_inventory_document_id IS NOT NULL;

CREATE OR REPLACE FUNCTION guard_journal_source_origin_immutable()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF (NEW.source_invoice_id,NEW.source_invoice_settlement_id,
     NEW.source_treasury_instrument_id,NEW.source_bank_statement_line_id,
     NEW.source_inventory_document_id)
    IS DISTINCT FROM
    (OLD.source_invoice_id,OLD.source_invoice_settlement_id,
     OLD.source_treasury_instrument_id,OLD.source_bank_statement_line_id,
     OLD.source_inventory_document_id) THEN
   RAISE EXCEPTION 'Journal source-document provenance is immutable';
 END IF;
 RETURN NEW;
END $$;

CREATE TABLE inventory_account_mappings(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL,
 mapping_role varchar(32) NOT NULL, account_id uuid NOT NULL,
 created_by uuid NOT NULL, updated_by uuid NOT NULL,
 created_at timestamptz NOT NULL DEFAULT now(), updated_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_inventory_mapping_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT fk_inventory_mapping_account FOREIGN KEY(tenant_id,company_id,account_id) REFERENCES accounts(tenant_id,company_id,id),
 CONSTRAINT uq_inventory_mapping_role UNIQUE(tenant_id,company_id,mapping_role),
 CONSTRAINT uq_inventory_mapping_account UNIQUE(tenant_id,company_id,account_id),
 CONSTRAINT ck_inventory_mapping_role CHECK(mapping_role IN('INVENTORY_ASSET','INVENTORY_RECEIPT_CLEARING','INVENTORY_COGS'))
);
ALTER TABLE inventory_account_mappings ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_inventory_account_mappings ON inventory_account_mappings
 USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid)
 WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);

CREATE OR REPLACE FUNCTION guard_inventory_account_mapping()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE expected_class text; actual_class text; active boolean; postable boolean;
BEGIN
 expected_class:=CASE NEW.mapping_role
  WHEN 'INVENTORY_ASSET' THEN 'ASSET'
  WHEN 'INVENTORY_RECEIPT_CLEARING' THEN 'LIABILITY'
  WHEN 'INVENTORY_COGS' THEN 'EXPENSE'
  ELSE NULL END;
 SELECT account_class,is_active,is_postable INTO actual_class,active,postable
  FROM accounts WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id AND id=NEW.account_id;
 IF expected_class IS NULL OR actual_class IS DISTINCT FROM expected_class OR NOT coalesce(active,false) OR NOT coalesce(postable,false) THEN
  RAISE EXCEPTION 'Inventory mapping must reference an active posting account of the required account class';
 END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_guard_inventory_account_mapping
 BEFORE INSERT OR UPDATE ON inventory_account_mappings
 FOR EACH ROW EXECUTE FUNCTION guard_inventory_account_mapping();

COMMIT;

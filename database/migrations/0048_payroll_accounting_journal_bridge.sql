BEGIN;

-- Payroll accounting mappings are company-specific; statutory accounts are never assumed.
CREATE TABLE payroll_account_mappings(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL,
 company_id uuid NOT NULL,
 mapping_role varchar(48) NOT NULL,
 account_id uuid NOT NULL,
 created_by uuid NOT NULL,
 updated_by uuid NOT NULL,
 created_at timestamptz NOT NULL DEFAULT now(),
 updated_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_payroll_mapping_company FOREIGN KEY(tenant_id,company_id)
  REFERENCES companies(tenant_id,id),
 CONSTRAINT fk_payroll_mapping_account FOREIGN KEY(tenant_id,company_id,account_id)
  REFERENCES accounts(tenant_id,company_id,id),
 CONSTRAINT uq_payroll_mapping_role UNIQUE(tenant_id,company_id,mapping_role),
 CONSTRAINT uq_payroll_mapping_account UNIQUE(tenant_id,company_id,account_id),
 CONSTRAINT ck_payroll_mapping_role CHECK(mapping_role IN(
  'PAYROLL_EXPENSE','EMPLOYER_CONTRIBUTION_EXPENSE','NET_PAYABLE',
  'EMPLOYEE_DEDUCTIONS_PAYABLE','INCOME_TAX_PAYABLE','EMPLOYER_CONTRIBUTIONS_PAYABLE'
 ))
);
ALTER TABLE payroll_account_mappings ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_payroll_account_mappings ON payroll_account_mappings
 USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid)
 WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);

ALTER TABLE journal_entries ADD COLUMN source_payroll_run_id uuid;
ALTER TABLE journal_entries ADD CONSTRAINT fk_journal_source_payroll_run
 FOREIGN KEY(tenant_id,company_id,source_payroll_run_id)
 REFERENCES payroll_runs(tenant_id,company_id,id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE journal_entries DROP CONSTRAINT ck_journal_single_source_origin;
ALTER TABLE journal_entries ADD CONSTRAINT ck_journal_single_source_origin CHECK(num_nonnulls(
 source_invoice_id,source_invoice_settlement_id,source_treasury_instrument_id,source_bank_statement_line_id,
 source_inventory_document_id,source_fixed_asset_event_id,source_cost_transaction_id,
 source_cost_allocation_batch_id,source_production_wip_event_id,source_payroll_run_id)<=1);
CREATE UNIQUE INDEX uq_journal_source_payroll_run
 ON journal_entries(tenant_id,company_id,source_payroll_run_id)
 WHERE source_payroll_run_id IS NOT NULL;

CREATE OR REPLACE FUNCTION guard_journal_source_origin_immutable()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF (NEW.source_invoice_id,NEW.source_invoice_settlement_id,NEW.source_treasury_instrument_id,
     NEW.source_bank_statement_line_id,NEW.source_inventory_document_id,NEW.source_fixed_asset_event_id,
     NEW.source_cost_transaction_id,NEW.source_cost_allocation_batch_id,NEW.source_production_wip_event_id,
     NEW.source_payroll_run_id)
 IS DISTINCT FROM
    (OLD.source_invoice_id,OLD.source_invoice_settlement_id,OLD.source_treasury_instrument_id,
     OLD.source_bank_statement_line_id,OLD.source_inventory_document_id,OLD.source_fixed_asset_event_id,
     OLD.source_cost_transaction_id,OLD.source_cost_allocation_batch_id,OLD.source_production_wip_event_id,
     OLD.source_payroll_run_id)
 THEN RAISE EXCEPTION 'Journal source-document provenance is immutable'; END IF;
 RETURN NEW;
END $$;

DROP TRIGGER IF EXISTS trg_journal_source_origin_immutable ON journal_entries;
CREATE TRIGGER trg_journal_source_origin_immutable
 BEFORE UPDATE ON journal_entries
 FOR EACH ROW EXECUTE FUNCTION guard_journal_source_origin_immutable();

COMMIT;

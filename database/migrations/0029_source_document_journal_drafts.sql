-- Link source commercial/treasury records to a single auditable journal draft.
BEGIN;

ALTER TABLE invoice_settlements
 ADD CONSTRAINT uq_invoice_settlement_tenant_company_id UNIQUE(tenant_id,company_id,id);

ALTER TABLE journal_entries
 ADD COLUMN source_invoice_id uuid,
 ADD COLUMN source_invoice_settlement_id uuid,
 ADD COLUMN source_treasury_instrument_id uuid;

ALTER TABLE journal_entries
 ADD CONSTRAINT fk_journal_source_invoice
 FOREIGN KEY(tenant_id,company_id,source_invoice_id)
 REFERENCES invoice_documents(tenant_id,company_id,id),
 ADD CONSTRAINT fk_journal_source_invoice_settlement
 FOREIGN KEY(tenant_id,company_id,source_invoice_settlement_id)
 REFERENCES invoice_settlements(tenant_id,company_id,id),
 ADD CONSTRAINT fk_journal_source_treasury_instrument
 FOREIGN KEY(tenant_id,company_id,source_treasury_instrument_id)
 REFERENCES treasury_instruments(tenant_id,company_id,id);

CREATE UNIQUE INDEX uq_journal_source_invoice
 ON journal_entries(tenant_id,company_id,source_invoice_id) WHERE source_invoice_id IS NOT NULL;
CREATE UNIQUE INDEX uq_journal_source_invoice_settlement
 ON journal_entries(tenant_id,company_id,source_invoice_settlement_id) WHERE source_invoice_settlement_id IS NOT NULL;
CREATE UNIQUE INDEX uq_journal_source_treasury_instrument
 ON journal_entries(tenant_id,company_id,source_treasury_instrument_id) WHERE source_treasury_instrument_id IS NOT NULL;

COMMIT;

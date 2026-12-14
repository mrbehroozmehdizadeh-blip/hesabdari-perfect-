-- Link a proposed bank adjustment journal to its immutable imported statement line.
-- A bank line can have at most one adjustment draft, regardless of API retry keys.
BEGIN;

ALTER TABLE journal_entries
    ADD COLUMN source_bank_statement_line_id uuid NULL;

ALTER TABLE journal_entries
    ADD CONSTRAINT fk_journal_source_bank_line
    FOREIGN KEY (tenant_id,company_id,source_bank_statement_line_id)
    REFERENCES bank_statement_lines(tenant_id,company_id,id);

CREATE UNIQUE INDEX uq_journal_source_bank_line
    ON journal_entries(tenant_id,company_id,source_bank_statement_line_id)
    WHERE source_bank_statement_line_id IS NOT NULL;

COMMIT;

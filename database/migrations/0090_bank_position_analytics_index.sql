-- Stage 8 batch 35B: deterministic latest-statement lookup for bank positions.
BEGIN;
CREATE INDEX IF NOT EXISTS ix_bank_statements_latest_position
 ON bank_statements(tenant_id,company_id,bank_account_id,statement_date DESC,imported_at DESC,id DESC);
COMMIT;

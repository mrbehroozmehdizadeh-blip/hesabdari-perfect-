-- Stage 8 batch 35: indexes for read-only treasury maturity analytics.
BEGIN;
CREATE INDEX IF NOT EXISTS ix_treasury_instruments_analytics_maturity
 ON treasury_instruments(tenant_id,company_id,currency_code,due_date,instrument_type,instrument_status)
 WHERE instrument_status IN ('RECEIVED','DEPOSITED','ISSUED');
CREATE INDEX IF NOT EXISTS ix_treasury_allocations_analytics_instrument
 ON treasury_instrument_invoice_allocations(tenant_id,company_id,instrument_id,created_at);
COMMIT;

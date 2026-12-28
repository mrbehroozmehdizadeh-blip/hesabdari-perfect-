BEGIN;
ALTER TABLE analytics_kpi_definitions
    DROP CONSTRAINT ck_analytics_kpi_measure;
ALTER TABLE analytics_kpi_definitions
    ADD CONSTRAINT ck_analytics_kpi_measure
    CHECK(measure_code IN(
      'debit','credit','net','quantity','inventory_value',
      'gross_earnings','employee_deductions','income_tax',
      'employer_contributions','net_pay','employee_count',
      'invoice_count','invoiced_amount','settled_amount','outstanding_amount','overdue_amount'
    ));

CREATE INDEX IF NOT EXISTS ix_invoice_documents_analytics_aging
    ON invoice_documents(tenant_id,company_id,invoice_type,currency_code,due_date,invoice_date)
    INCLUDE(grand_total);
CREATE INDEX IF NOT EXISTS ix_invoice_settlements_analytics_aging
    ON invoice_settlements(tenant_id,company_id,invoice_id,settlement_date)
    INCLUDE(amount);
COMMIT;

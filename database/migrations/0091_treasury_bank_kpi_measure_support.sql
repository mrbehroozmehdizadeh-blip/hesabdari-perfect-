-- Extend governed KPI measure storage and units for treasury and bank analytics.
BEGIN;
ALTER TABLE analytics_kpi_definitions
    ALTER COLUMN measure_code TYPE varchar(32);
ALTER TABLE analytics_kpi_definitions
    DROP CONSTRAINT ck_analytics_kpi_measure;
ALTER TABLE analytics_kpi_definitions
    ADD CONSTRAINT ck_analytics_kpi_measure
    CHECK(measure_code IN(
      'debit','credit','net','quantity','inventory_value',
      'gross_earnings','employee_deductions','income_tax',
      'employer_contributions','net_pay','employee_count',
      'invoice_count','invoiced_amount','settled_amount','outstanding_amount','overdue_amount',
      'instrument_count','face_amount','allocated_amount','unallocated_amount',
      'account_count','opening_balance','closing_balance'
    ));
COMMIT;

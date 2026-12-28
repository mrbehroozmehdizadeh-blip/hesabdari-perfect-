BEGIN;
ALTER TABLE analytics_kpi_definitions
    DROP CONSTRAINT ck_analytics_kpi_measure;
ALTER TABLE analytics_kpi_definitions
    ADD CONSTRAINT ck_analytics_kpi_measure
    CHECK(measure_code IN(
      'debit','credit','net','quantity','inventory_value',
      'gross_earnings','employee_deductions','income_tax',
      'employer_contributions','net_pay','employee_count'
    ));

CREATE INDEX IF NOT EXISTS ix_payroll_runs_analytics_summary
    ON payroll_runs(tenant_id,company_id,run_status,payroll_period_id,currency_code)
    INCLUDE(gross_earnings,employee_deductions,income_tax,employer_contributions,net_pay,employee_count);
COMMIT;

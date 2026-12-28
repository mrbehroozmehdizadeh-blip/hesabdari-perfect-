BEGIN;
ALTER TABLE analytics_kpi_definitions
    ALTER COLUMN measure_code TYPE varchar(32);
ALTER TABLE analytics_kpi_definitions
    DROP CONSTRAINT ck_analytics_kpi_measure;
ALTER TABLE analytics_kpi_definitions
    ADD CONSTRAINT ck_analytics_kpi_measure
    CHECK(measure_code IN('debit','credit','net','quantity','inventory_value'));
COMMIT;

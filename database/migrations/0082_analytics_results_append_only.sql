-- Stage 8: enforce append-only semantics at the database layer for analytical results and KPI snapshots.
BEGIN;
CREATE OR REPLACE FUNCTION reject_immutable_analytics_record()
RETURNS trigger LANGUAGE plpgsql AS $immutable_analytics$
BEGIN
 RAISE EXCEPTION 'Analytical result and KPI snapshot records are immutable';
END;
$immutable_analytics$;
CREATE TRIGGER trg_analytics_report_result_immutable
 BEFORE UPDATE OR DELETE ON analytics_report_run_results
 FOR EACH ROW EXECUTE FUNCTION reject_immutable_analytics_record();
CREATE TRIGGER trg_analytics_kpi_snapshot_immutable
 BEFORE UPDATE OR DELETE ON analytics_kpi_snapshots
 FOR EACH ROW EXECUTE FUNCTION reject_immutable_analytics_record();
COMMIT;

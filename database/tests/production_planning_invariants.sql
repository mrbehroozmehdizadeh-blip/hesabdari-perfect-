BEGIN;
DO $$
BEGIN
 IF NOT EXISTS(SELECT 1 FROM pg_policies WHERE tablename='production_orders' AND policyname='tenant_production_orders') THEN
  RAISE EXCEPTION 'Production orders must have tenant RLS';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_policies WHERE tablename='production_boms' AND policyname='tenant_production_boms') THEN
  RAISE EXCEPTION 'Production BOMs must have tenant RLS';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_indexes WHERE indexname='uq_production_reservation_order_line') THEN
  RAISE EXCEPTION 'A production order material line must have at most one reservation';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_production_order_lifecycle' AND NOT tgisinternal) THEN
  RAISE EXCEPTION 'Production order lifecycle must be guarded';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_production_bom_line_mutation' AND NOT tgisinternal) THEN
  RAISE EXCEPTION 'Activated BOM lines must be immutable';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_production_reservation_transition' AND NOT tgisinternal) THEN
  RAISE EXCEPTION 'Production reservations must be lifecycle-controlled';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_production_event_append_only' AND NOT tgisinternal) THEN
  RAISE EXCEPTION 'Production order events must be append-only';
 END IF;
END $$;
ROLLBACK;

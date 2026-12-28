BEGIN;
DO $$
BEGIN
 IF NOT EXISTS(
  SELECT 1 FROM information_schema.columns
   WHERE table_schema='public' AND table_name='analytics_kpi_definitions'
     AND column_name='measure_code' AND character_maximum_length>=15
 ) THEN RAISE EXCEPTION 'KPI measure_code column is too short for inventory measure identifiers'; END IF;
 IF NOT EXISTS(
  SELECT 1 FROM pg_constraint
   WHERE conname='ck_analytics_kpi_measure'
     AND pg_get_constraintdef(oid) LIKE '%inventory_value%'
     AND pg_get_constraintdef(oid) LIKE '%quantity%'
 ) THEN RAISE EXCEPTION 'KPI measure constraint does not allow inventory measures'; END IF;
END $$;
ROLLBACK;

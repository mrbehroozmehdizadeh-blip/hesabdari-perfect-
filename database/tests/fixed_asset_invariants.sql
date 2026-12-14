BEGIN;
DO $$
BEGIN
 IF NOT EXISTS(SELECT 1 FROM pg_policies WHERE tablename='fixed_assets' AND policyname='tenant_fixed_assets') THEN
  RAISE EXCEPTION 'Fixed assets must have tenant RLS';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_policies WHERE tablename='fixed_asset_events' AND policyname='tenant_fixed_asset_events') THEN
  RAISE EXCEPTION 'Fixed asset events must have tenant RLS';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_indexes WHERE indexname='uq_fae_acquisition_once') THEN
  RAISE EXCEPTION 'Each fixed asset must have one acquisition event';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_fixed_asset_master_guard' AND NOT tgisinternal) THEN
  RAISE EXCEPTION 'Fixed asset master mutations must be guarded';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_fixed_asset_event_guard' AND NOT tgisinternal) THEN
  RAISE EXCEPTION 'Fixed asset events must be append-only and workflow-controlled';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_fixed_asset_mapping_guard' AND NOT tgisinternal) THEN
  RAISE EXCEPTION 'Fixed asset account mappings must be validated';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='ck_journal_single_source_origin') THEN
  RAISE EXCEPTION 'Journal source provenance constraint is missing';
 END IF;
END $$;
ROLLBACK;

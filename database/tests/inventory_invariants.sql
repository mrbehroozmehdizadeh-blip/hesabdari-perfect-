BEGIN;
DO $$
BEGIN
 IF NOT EXISTS(SELECT 1 FROM pg_policies WHERE tablename='inventory_stock_ledger' AND policyname='tenant_inventory_ledger') THEN
  RAISE EXCEPTION 'Inventory stock ledger must have tenant RLS policy';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_inventory_ledger_append_only' AND NOT tgisinternal) THEN
  RAISE EXCEPTION 'Inventory stock ledger must be append-only';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_inventory_document_immutable' AND NOT tgisinternal) THEN
  RAISE EXCEPTION 'Posted inventory documents must be immutable';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='ck_journal_single_source_origin') THEN
  RAISE EXCEPTION 'Journal must enforce one source-document origin';
 END IF;
END $$;
ROLLBACK;

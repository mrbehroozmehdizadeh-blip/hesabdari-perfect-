BEGIN;
DO $$
BEGIN
 IF NOT EXISTS(SELECT 1 FROM pg_policies WHERE tablename='cost_transactions' AND policyname='tenant_cost_transactions') THEN RAISE EXCEPTION 'Cost transactions must have tenant RLS'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_policies WHERE tablename='cost_allocation_batches' AND policyname='tenant_cost_allocation_batches') THEN RAISE EXCEPTION 'Cost allocation batches must have tenant RLS'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_cost_transaction_append_only' AND NOT tgisinternal) THEN RAISE EXCEPTION 'Cost transactions must be immutable'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_cost_allocation_lines_append_only' AND NOT tgisinternal) THEN RAISE EXCEPTION 'Cost allocation lines must be immutable'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='ck_journal_single_source_origin') THEN RAISE EXCEPTION 'Journal provenance constraint must include cost sources'; END IF;
END $$;
ROLLBACK;

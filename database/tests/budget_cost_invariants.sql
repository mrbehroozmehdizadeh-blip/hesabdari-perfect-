BEGIN;
DO $$
BEGIN
 IF NOT EXISTS(SELECT 1 FROM pg_policies WHERE tablename='budget_headers' AND policyname='tenant_budget_headers') THEN RAISE EXCEPTION 'Budget headers must have tenant RLS'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_policies WHERE tablename='budget_lines' AND policyname='tenant_budget_lines') THEN RAISE EXCEPTION 'Budget lines must have tenant RLS'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_budget_header_lifecycle' AND NOT tgisinternal) THEN RAISE EXCEPTION 'Budget maker-checker lifecycle guard is missing'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_budget_line_mutation' AND NOT tgisinternal) THEN RAISE EXCEPTION 'Budget line draft-only guard is missing'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_journal_line_cost_dimensions' AND NOT tgisinternal) THEN RAISE EXCEPTION 'Journal cost dimensions must be validated'; END IF;
END $$;
ROLLBACK;

BEGIN;
DO $$
BEGIN
 IF NOT EXISTS(SELECT 1 FROM pg_policies WHERE tablename='budget_control_policies' AND policyname='tenant_budget_control_policies') THEN RAISE EXCEPTION 'Budget control policy must have tenant RLS'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_policies WHERE tablename='budget_control_events' AND policyname='tenant_budget_control_events') THEN RAISE EXCEPTION 'Budget control events must have tenant RLS'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_indexes WHERE indexname='uq_budget_active_approved_version') THEN RAISE EXCEPTION 'Only one approved version per budget code and fiscal year is allowed'; END IF;
END $$;
ROLLBACK;

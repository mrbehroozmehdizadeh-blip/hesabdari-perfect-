BEGIN;
DO $$
BEGIN
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='ck_cost_rule_basis') THEN RAISE EXCEPTION 'Cost allocation basis validation is missing'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='ck_cost_batch_line_driver') THEN RAISE EXCEPTION 'Allocation driver evidence must be stored'; END IF;
END $$;
ROLLBACK;

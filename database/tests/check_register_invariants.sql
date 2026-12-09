DO $$
BEGIN
    IF to_regclass('public.financial_instruments') IS NULL THEN
        RAISE EXCEPTION 'Financial instruments table is missing';
    END IF;
    IF to_regclass('public.financial_instrument_status_history') IS NULL THEN
        RAISE EXCEPTION 'Financial instrument status history table is missing';
    END IF;
    IF NOT EXISTS (SELECT 1 FROM pg_policies WHERE schemaname='public' AND tablename='financial_instruments' AND policyname='tenant_isolation_financial_instruments') THEN
        RAISE EXCEPTION 'Financial instrument tenant isolation policy is missing';
    END IF;
    IF NOT EXISTS (SELECT 1 FROM pg_policies WHERE schemaname='public' AND tablename='financial_instrument_status_history' AND policyname='tenant_isolation_instrument_history') THEN
        RAISE EXCEPTION 'Financial instrument history tenant isolation policy is missing';
    END IF;
    IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname='fk_financial_instrument_bank' AND contype='f') THEN
        RAISE EXCEPTION 'Financial instrument bank-account company foreign key is missing';
    END IF;
    IF NOT EXISTS (SELECT 1 FROM pg_indexes WHERE schemaname='public' AND indexname='uq_financial_instrument_number') THEN
        RAISE EXCEPTION 'Financial instrument duplicate-number guard is missing';
    END IF;
    IF NOT EXISTS (SELECT 1 FROM pg_indexes WHERE schemaname='public' AND indexname='ix_financial_instruments_due') THEN
        RAISE EXCEPTION 'Financial instrument due-date index is missing';
    END IF;
END $$;

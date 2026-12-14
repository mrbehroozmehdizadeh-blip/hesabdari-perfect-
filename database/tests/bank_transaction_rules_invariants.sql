DO $$
BEGIN
    IF to_regclass('public.bank_transaction_rules') IS NULL THEN
        RAISE EXCEPTION 'Bank transaction rules table is missing';
    END IF;
    IF NOT EXISTS (SELECT 1 FROM pg_policies WHERE schemaname='public' AND tablename='bank_transaction_rules' AND policyname='tenant_isolation_bank_transaction_rules') THEN
        RAISE EXCEPTION 'Bank transaction rules tenant isolation policy is missing';
    END IF;
    IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname='fk_bank_rule_account' AND contype='f') THEN
        RAISE EXCEPTION 'Bank transaction rule counterpart account tenant/company foreign key is missing';
    END IF;
    IF NOT EXISTS (
        SELECT 1
          FROM pg_index i
          JOIN pg_class idx ON idx.oid=i.indexrelid
          JOIN pg_namespace ns ON ns.oid=idx.relnamespace
         WHERE ns.nspname='public' AND idx.relname='ix_bank_rules_active_priority'
           AND i.indisvalid AND i.indpred IS NOT NULL
           AND replace(replace(pg_get_expr(i.indpred,i.indrelid),'(',''),')','')='is_active'
    ) THEN
        RAISE EXCEPTION 'Bank transaction rule priority index is missing';
    END IF;
END $$;

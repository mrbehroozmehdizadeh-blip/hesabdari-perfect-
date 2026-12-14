-- Verify that bank adjustment journals retain a tenant/company-safe, unique source link.
DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM information_schema.columns
         WHERE table_schema='public' AND table_name='journal_entries'
           AND column_name='source_bank_statement_line_id' AND is_nullable='YES'
    ) THEN
        RAISE EXCEPTION 'Journal source bank statement line column is missing';
    END IF;

    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint
         WHERE conname='fk_journal_source_bank_line' AND contype='f'
    ) THEN
        RAISE EXCEPTION 'Journal source bank line composite foreign key is missing';
    END IF;

    IF NOT EXISTS (
        SELECT 1 FROM pg_indexes
         WHERE schemaname='public' AND indexname='uq_journal_source_bank_line'
           AND indexdef ILIKE '%UNIQUE INDEX%'
           AND indexdef ILIKE '%WHERE (source_bank_statement_line_id IS NOT NULL)%'
    ) THEN
        RAISE EXCEPTION 'Unique partial index for bank adjustment source is missing';
    END IF;
END $$;

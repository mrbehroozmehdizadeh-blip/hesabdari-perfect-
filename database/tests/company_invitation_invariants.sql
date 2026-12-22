DO $$
BEGIN
 IF NOT EXISTS(SELECT 1 FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace WHERE n.nspname=current_schema() AND c.relname='company_invitations' AND c.relrowsecurity) THEN RAISE EXCEPTION 'invitation RLS missing'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_indexes WHERE schemaname=current_schema() AND indexname='uq_company_invitation_pending_email') THEN RAISE EXCEPTION 'pending invitation uniqueness missing'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conrelid='company_invitations'::regclass AND conname='ck_company_invitation_token_hash') THEN RAISE EXCEPTION '32-byte token digest constraint missing'; END IF;
 IF EXISTS(SELECT 1 FROM information_schema.columns WHERE table_schema=current_schema() AND table_name='company_invitations' AND column_name IN('token','raw_token','invitation_code')) THEN RAISE EXCEPTION 'raw invitation token persisted'; END IF;
END $$;

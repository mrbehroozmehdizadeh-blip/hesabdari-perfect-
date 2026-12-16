BEGIN;

DO $$
BEGIN
 IF to_regclass('public.production_execution_runs') IS NULL OR to_regclass('public.production_execution_events') IS NULL THEN
  RAISE EXCEPTION 'Production execution tables are missing';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_class WHERE oid='public.production_execution_runs'::regclass AND relrowsecurity)
  OR NOT EXISTS(SELECT 1 FROM pg_class WHERE oid='public.production_execution_events'::regclass AND relrowsecurity)
 THEN RAISE EXCEPTION 'Production execution tables must enforce row-level security'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_production_execution_run_guard' AND NOT tgisinternal)
  OR NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_production_execution_event_append_only' AND NOT tgisinternal)
 THEN RAISE EXCEPTION 'Production execution lifecycle guards are missing'; END IF;
 IF NOT EXISTS(SELECT 1 FROM authorization_permissions WHERE permission_code='PRODUCTION_EXECUTION_MANAGE')
  OR NOT EXISTS(SELECT 1 FROM role_permissions WHERE role_code='FINANCE_ACCOUNTANT' AND permission_code='PRODUCTION_EXECUTION_MANAGE')
 THEN RAISE EXCEPTION 'Production execution permissions are missing'; END IF;
END $$;

ROLLBACK;

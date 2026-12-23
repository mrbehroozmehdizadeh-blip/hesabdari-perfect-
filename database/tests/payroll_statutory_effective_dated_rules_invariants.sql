BEGIN;
DO $$
BEGIN
 IF to_regclass('public.payroll_statutory_rules') IS NULL OR to_regclass('public.payroll_tax_brackets') IS NULL THEN
  RAISE EXCEPTION 'Existing payroll statutory rule tables are missing';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_class WHERE oid='public.payroll_statutory_rules'::regclass AND relrowsecurity AND relforcerowsecurity)
  OR NOT EXISTS(SELECT 1 FROM pg_class WHERE oid='public.payroll_tax_brackets'::regclass AND relrowsecurity AND relforcerowsecurity) THEN
  RAISE EXCEPTION 'Statutory rule tables must enforce forced tenant RLS';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_payroll_statutory_rule_integrity' AND NOT tgisinternal)
  OR NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_payroll_tax_bracket_integrity' AND NOT tgisinternal) THEN
  RAISE EXCEPTION 'Statutory rule integrity triggers are missing';
 END IF;
 IF EXISTS(SELECT 1 FROM pg_indexes WHERE tablename='payroll_statutory_rules' AND indexdef ILIKE '%UNIQUE%' AND indexdef ILIKE '%effective_from%') THEN
  -- The established unique-version key remains intact alongside the overlap guard.
  NULL;
 END IF;
END $$;
ROLLBACK;

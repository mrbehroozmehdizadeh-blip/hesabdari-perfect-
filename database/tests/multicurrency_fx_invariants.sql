-- Rollback-only multi-currency and FX exposure integrity invariants.
BEGIN;
DO $$
BEGIN
 IF NOT EXISTS(SELECT 1 FROM pg_policies WHERE tablename='company_currencies' AND policyname='tenant_isolation_company_currencies') THEN
  RAISE EXCEPTION 'Company currencies must be tenant isolated';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_policies WHERE tablename='exchange_rate_quotes' AND policyname='tenant_isolation_exchange_rate_quotes') THEN
  RAISE EXCEPTION 'Exchange rate quotes must be tenant isolated';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_policies WHERE tablename='fx_exposure_snapshots' AND policyname='tenant_isolation_fx_exposure_snapshots') THEN
  RAISE EXCEPTION 'FX exposure snapshots must be tenant isolated';
 END IF;
 IF EXISTS(SELECT 1 FROM pg_class WHERE relname IN('company_currencies','exchange_rate_quotes','fx_exposure_snapshots') AND (NOT relrowsecurity OR NOT relforcerowsecurity)) THEN
  RAISE EXCEPTION 'Multi-currency tables must force tenant RLS';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_indexes WHERE indexname='uq_company_single_functional_currency') THEN
  RAISE EXCEPTION 'A company can have only one functional currency';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_exchange_rate_quote_guard' AND NOT tgisinternal) THEN
  RAISE EXCEPTION 'Exchange rate quote immutability and currency guard is missing';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_fx_exposure_snapshot_guard' AND NOT tgisinternal) THEN
  RAISE EXCEPTION 'FX exposure quote reconciliation guard is missing';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='ck_fx_snapshot_values') THEN
  RAISE EXCEPTION 'FX exposure values must reconcile before snapshot';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM company_currencies cc JOIN companies c ON c.tenant_id=cc.tenant_id AND c.id=cc.company_id
  WHERE cc.currency_code=c.functional_currency AND cc.is_functional) THEN
  RAISE EXCEPTION 'Every company functional currency must be registered';
 END IF;
END $$;
ROLLBACK;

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

DO $$
DECLARE
 t uuid:=gen_random_uuid(); c uuid:=gen_random_uuid(); usd_rate uuid:=gen_random_uuid();
 actor uuid:=gen_random_uuid(); blocked boolean;
BEGIN
 INSERT INTO tenants(id,tenant_code,display_name) VALUES(t,'FX-'||replace(t::text,'-',''),'FX invariant test');
 INSERT INTO companies(id,tenant_id,company_code,legal_name,functional_currency)
 VALUES(c,t,'FX-TEST','FX test company','IRR');
 IF NOT EXISTS(SELECT 1 FROM company_currencies WHERE tenant_id=t AND company_id=c AND currency_code='IRR' AND is_functional) THEN
  RAISE EXCEPTION 'New company functional currency was not seeded';
 END IF;
 INSERT INTO company_currencies(tenant_id,company_id,currency_code,currency_name,minor_units,created_by)
 VALUES(t,c,'USD','US Dollar',2,actor);
 INSERT INTO exchange_rate_quotes(id,tenant_id,company_id,base_currency,quote_currency,rate_type,exchange_rate,effective_at,source_name,source_reference,created_by)
 VALUES(usd_rate,t,c,'USD','IRR','CLOSING',900000,now(),'TEST','FX-TEST-1',actor);
 INSERT INTO fx_exposure_snapshots(tenant_id,company_id,as_of_date,currency_code,functional_currency_code,receivables,payables,treasury_net,net_exposure,exchange_rate,functional_equivalent,rate_quote_id,created_by)
 VALUES(t,c,current_date,'USD','IRR',1000,200,50,850,900000,765000000,usd_rate,actor);
 IF NOT EXISTS(SELECT 1 FROM fx_exposure_snapshots WHERE tenant_id=t AND company_id=c AND net_exposure=850 AND functional_equivalent=765000000) THEN
  RAISE EXCEPTION 'FX exposure snapshot did not reconcile';
 END IF;
 blocked:=false;
 BEGIN
  UPDATE exchange_rate_quotes SET exchange_rate=1 WHERE tenant_id=t AND company_id=c AND id=usd_rate;
 EXCEPTION WHEN raise_exception THEN blocked:=true;
 END;
 IF NOT blocked THEN RAISE EXCEPTION 'Exchange rate quote was mutable'; END IF;
 blocked:=false;
 BEGIN
  INSERT INTO fx_exposure_snapshots(tenant_id,company_id,as_of_date,currency_code,functional_currency_code,receivables,payables,treasury_net,net_exposure,exchange_rate,functional_equivalent,rate_quote_id,created_by)
  VALUES(t,c,current_date+1,'USD','IRR',1000,200,50,850,1,850,usd_rate,actor);
 EXCEPTION WHEN raise_exception THEN blocked:=true;
 END;
 IF NOT blocked THEN RAISE EXCEPTION 'FX snapshot accepted a rate different from its source quote'; END IF;
END $$;
ROLLBACK;

-- Stage 6 foundation: company currency configuration, immutable FX quotes and reconciled exposure snapshots.
BEGIN;

CREATE TABLE company_currencies(
 tenant_id uuid NOT NULL, company_id uuid NOT NULL,
 currency_code varchar(3) NOT NULL, currency_name varchar(100) NOT NULL DEFAULT '',
 minor_units smallint NOT NULL DEFAULT 2,
 is_functional boolean NOT NULL DEFAULT false, is_active boolean NOT NULL DEFAULT true,
 created_by uuid NOT NULL, created_at timestamptz NOT NULL DEFAULT now(),
 PRIMARY KEY(tenant_id,company_id,currency_code),
 CONSTRAINT fk_company_currency_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT ck_company_currency_code CHECK(currency_code ~ '^[A-Z]{3}$'),
 CONSTRAINT ck_company_currency_minor_units CHECK(minor_units BETWEEN 0 AND 4)
);
CREATE UNIQUE INDEX uq_company_single_functional_currency
 ON company_currencies(tenant_id,company_id) WHERE is_functional;
INSERT INTO company_currencies(tenant_id,company_id,currency_code,currency_name,minor_units,is_functional,is_active,created_by)
 SELECT tenant_id,id,functional_currency,functional_currency,0,true,true,gen_random_uuid() FROM companies
 ON CONFLICT(tenant_id,company_id,currency_code) DO NOTHING;

CREATE OR REPLACE FUNCTION seed_company_functional_currency()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 INSERT INTO company_currencies(tenant_id,company_id,currency_code,currency_name,minor_units,is_functional,is_active,created_by)
 VALUES(NEW.tenant_id,NEW.id,NEW.functional_currency,NEW.functional_currency,0,true,true,gen_random_uuid())
 ON CONFLICT(tenant_id,company_id,currency_code) DO NOTHING;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_seed_company_functional_currency
 AFTER INSERT ON companies
 FOR EACH ROW EXECUTE FUNCTION seed_company_functional_currency();

CREATE OR REPLACE FUNCTION guard_company_currency()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE functional_code varchar(3);
BEGIN
 IF TG_OP='DELETE' THEN
  IF OLD.is_functional OR EXISTS(SELECT 1 FROM exchange_rate_quotes q WHERE q.tenant_id=OLD.tenant_id AND q.company_id=OLD.company_id AND (q.base_currency=OLD.currency_code OR q.quote_currency=OLD.currency_code)) THEN
   RAISE EXCEPTION 'Functional or referenced company currencies cannot be deleted';
  END IF;
  RETURN OLD;
 END IF;
 SELECT functional_currency INTO functional_code FROM companies WHERE tenant_id=NEW.tenant_id AND id=NEW.company_id;
 IF NOT FOUND THEN RAISE EXCEPTION 'Company currency scope is invalid'; END IF;
 IF NEW.is_functional AND NEW.currency_code<>functional_code THEN RAISE EXCEPTION 'Functional currency must match company functional currency'; END IF;
 IF OLD IS NOT NULL AND OLD.is_functional AND (NEW.currency_code,NEW.is_functional) IS DISTINCT FROM (OLD.currency_code,OLD.is_functional) THEN
  RAISE EXCEPTION 'Functional currency identity cannot be changed here';
 END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_company_currency_guard
 BEFORE INSERT OR UPDATE OR DELETE ON company_currencies
 FOR EACH ROW EXECUTE FUNCTION guard_company_currency();

CREATE TABLE exchange_rate_quotes(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL,
 base_currency varchar(3) NOT NULL, quote_currency varchar(3) NOT NULL,
 rate_type varchar(12) NOT NULL,
 exchange_rate numeric(28,12) NOT NULL,
 effective_at timestamptz NOT NULL,
 source_name varchar(120) NOT NULL, source_reference varchar(160) NOT NULL DEFAULT '',
 created_by uuid NOT NULL, created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_fx_quote_base_currency FOREIGN KEY(tenant_id,company_id,base_currency) REFERENCES company_currencies(tenant_id,company_id,currency_code),
 CONSTRAINT fk_fx_quote_quote_currency FOREIGN KEY(tenant_id,company_id,quote_currency) REFERENCES company_currencies(tenant_id,company_id,currency_code),
 CONSTRAINT uq_fx_quote_scope UNIQUE(tenant_id,company_id,id,base_currency,quote_currency),
 CONSTRAINT uq_fx_quote_source UNIQUE(tenant_id,company_id,base_currency,quote_currency,rate_type,effective_at,source_name,source_reference),
 CONSTRAINT ck_fx_quote_currency_pair CHECK(base_currency<>quote_currency),
 CONSTRAINT ck_fx_quote_rate_type CHECK(rate_type IN('SPOT','CLOSING','CONTRACTUAL','AVERAGE')),
 CONSTRAINT ck_fx_quote_rate_positive CHECK(exchange_rate>0),
 CONSTRAINT ck_fx_quote_source CHECK(length(btrim(source_name)) BETWEEN 1 AND 120)
);
CREATE INDEX ix_fx_quotes_effective ON exchange_rate_quotes(tenant_id,company_id,base_currency,quote_currency,rate_type,effective_at DESC);

CREATE OR REPLACE FUNCTION guard_exchange_rate_quote()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP<>'INSERT' THEN RAISE EXCEPTION 'Exchange rate quotes are append-only; corrections require a new quote'; END IF;
 IF NOT EXISTS(SELECT 1 FROM company_currencies c WHERE c.tenant_id=NEW.tenant_id AND c.company_id=NEW.company_id AND c.currency_code=NEW.base_currency AND c.is_active)
 OR NOT EXISTS(SELECT 1 FROM company_currencies c WHERE c.tenant_id=NEW.tenant_id AND c.company_id=NEW.company_id AND c.currency_code=NEW.quote_currency AND c.is_active) THEN
  RAISE EXCEPTION 'Both currencies must be active for the company';
 END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_exchange_rate_quote_guard
 BEFORE INSERT OR UPDATE OR DELETE ON exchange_rate_quotes
 FOR EACH ROW EXECUTE FUNCTION guard_exchange_rate_quote();

CREATE TABLE fx_exposure_snapshots(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL,
 as_of_date date NOT NULL,
 currency_code varchar(3) NOT NULL, functional_currency_code varchar(3) NOT NULL,
 receivables numeric(28,8) NOT NULL DEFAULT 0,
 payables numeric(28,8) NOT NULL DEFAULT 0,
 treasury_net numeric(28,8) NOT NULL DEFAULT 0,
 net_exposure numeric(28,8) NOT NULL,
 exchange_rate numeric(28,12) NOT NULL,
 functional_equivalent numeric(28,8) NOT NULL,
 rate_quote_id uuid,
 snapshot_payload jsonb NOT NULL DEFAULT '{}'::jsonb,
 created_by uuid NOT NULL, created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_fx_snapshot_currency FOREIGN KEY(tenant_id,company_id,currency_code) REFERENCES company_currencies(tenant_id,company_id,currency_code),
 CONSTRAINT fk_fx_snapshot_functional_currency FOREIGN KEY(tenant_id,company_id,functional_currency_code) REFERENCES company_currencies(tenant_id,company_id,currency_code),
 CONSTRAINT fk_fx_snapshot_rate_quote FOREIGN KEY(tenant_id,company_id,rate_quote_id,currency_code,functional_currency_code)
  REFERENCES exchange_rate_quotes(tenant_id,company_id,id,base_currency,quote_currency),
 CONSTRAINT uq_fx_snapshot_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_fx_snapshot_date_currency UNIQUE(tenant_id,company_id,as_of_date,currency_code),
 CONSTRAINT ck_fx_snapshot_values CHECK(receivables>=0 AND payables>=0 AND exchange_rate>0 AND net_exposure=receivables-payables+treasury_net AND functional_equivalent=round(net_exposure*exchange_rate,8)),
 CONSTRAINT ck_fx_snapshot_rate_origin CHECK(
  (currency_code=functional_currency_code AND rate_quote_id IS NULL AND exchange_rate=1) OR
  (currency_code<>functional_currency_code AND rate_quote_id IS NOT NULL)
 ),
 CONSTRAINT ck_fx_snapshot_payload CHECK(jsonb_typeof(snapshot_payload)='object')
);
CREATE INDEX ix_fx_snapshots_asof ON fx_exposure_snapshots(tenant_id,company_id,as_of_date DESC,currency_code);

DO $$
DECLARE t text;
BEGIN
 FOREACH t IN ARRAY ARRAY['company_currencies','exchange_rate_quotes','fx_exposure_snapshots'] LOOP
  EXECUTE format('ALTER TABLE %I ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('CREATE POLICY %I ON %I USING(tenant_id=nullif(current_setting(''app.tenant_id'',true),'''')::uuid) WITH CHECK(tenant_id=nullif(current_setting(''app.tenant_id'',true),'''')::uuid)','tenant_isolation_'||t,t);
  EXECUTE format('ALTER TABLE %I FORCE ROW LEVEL SECURITY',t);
 END LOOP;
END $$;
GRANT SELECT,INSERT,UPDATE,DELETE ON TABLE company_currencies TO samaneh_runtime;
GRANT SELECT,INSERT ON TABLE exchange_rate_quotes,fx_exposure_snapshots TO samaneh_runtime;

CREATE OR REPLACE FUNCTION guard_fx_exposure_snapshot()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE quote_rate numeric(28,12);
BEGIN
 IF TG_OP<>'INSERT' THEN RAISE EXCEPTION 'FX exposure snapshots are append-only'; END IF;
 IF NEW.currency_code=NEW.functional_currency_code THEN
  IF NEW.exchange_rate<>1 OR NEW.rate_quote_id IS NOT NULL THEN RAISE EXCEPTION 'Functional currency exposure must use a unit rate'; END IF;
 ELSE
  SELECT exchange_rate INTO quote_rate FROM exchange_rate_quotes
   WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id AND id=NEW.rate_quote_id
     AND base_currency=NEW.currency_code AND quote_currency=NEW.functional_currency_code;
  IF quote_rate IS NULL OR quote_rate<>NEW.exchange_rate THEN RAISE EXCEPTION 'Snapshot must use the exact approved quote for its currency pair'; END IF;
 END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_fx_exposure_snapshot_guard
 BEFORE INSERT OR UPDATE OR DELETE ON fx_exposure_snapshots
 FOR EACH ROW EXECUTE FUNCTION guard_fx_exposure_snapshot();

COMMIT;

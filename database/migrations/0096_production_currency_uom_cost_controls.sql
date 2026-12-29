-- Stage 8 Batch 42: preserve functional-currency and item-specific UOM provenance in production costing.
BEGIN;

-- Cost transaction amount remains the company's functional-currency ledger amount.
-- Source amount/currency and the exact immutable FX quote are retained separately.
ALTER TABLE cost_transactions
  ADD COLUMN source_currency_code varchar(3),
  ADD COLUMN source_amount numeric(28,8),
  ADD COLUMN functional_currency_code varchar(3),
  ADD COLUMN fx_rate_quote_id uuid,
  ADD COLUMN applied_exchange_rate numeric(28,12);

ALTER TABLE cost_transactions DISABLE TRIGGER trg_cost_transaction_append_only;
UPDATE cost_transactions ct
   SET source_currency_code=c.functional_currency,
       source_amount=ct.amount,
       functional_currency_code=c.functional_currency,
       applied_exchange_rate=1
  FROM companies c
 WHERE c.tenant_id=ct.tenant_id AND c.id=ct.company_id;

ALTER TABLE cost_transactions ENABLE TRIGGER trg_cost_transaction_append_only;

ALTER TABLE cost_transactions
  ALTER COLUMN source_currency_code SET NOT NULL,
  ALTER COLUMN source_amount SET NOT NULL,
  ALTER COLUMN functional_currency_code SET NOT NULL,
  ALTER COLUMN applied_exchange_rate SET NOT NULL,
  ADD CONSTRAINT fk_cost_tx_source_currency
    FOREIGN KEY(tenant_id,company_id,source_currency_code)
    REFERENCES company_currencies(tenant_id,company_id,currency_code),
  ADD CONSTRAINT fk_cost_tx_functional_currency
    FOREIGN KEY(tenant_id,company_id,functional_currency_code)
    REFERENCES company_currencies(tenant_id,company_id,currency_code),
  ADD CONSTRAINT fk_cost_tx_fx_quote
    FOREIGN KEY(tenant_id,company_id,fx_rate_quote_id,source_currency_code,functional_currency_code)
    REFERENCES exchange_rate_quotes(tenant_id,company_id,id,base_currency,quote_currency),
  ADD CONSTRAINT ck_cost_tx_fx_values CHECK(
    source_amount>0 AND applied_exchange_rate>0 AND amount>0
    AND (
      (source_currency_code=functional_currency_code AND fx_rate_quote_id IS NULL
       AND applied_exchange_rate=1 AND amount=source_amount)
      OR
      (source_currency_code<>functional_currency_code AND fx_rate_quote_id IS NOT NULL)
    )
  );

CREATE INDEX ix_cost_transactions_currency_date
 ON cost_transactions(tenant_id,company_id,source_currency_code,functional_currency_code,transaction_date);

CREATE OR REPLACE FUNCTION guard_cost_transaction_insert()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  company_currency varchar(3);
  quote_rate numeric(28,12);
  quote_effective_at timestamptz;
BEGIN
  IF TG_OP<>'INSERT' OR current_setting('app.cost_transaction_posting',true) IS DISTINCT FROM 'on' THEN
    RAISE EXCEPTION 'Cost transactions are immutable and must be created through the journal workflow';
  END IF;

  SELECT functional_currency INTO company_currency
    FROM companies
   WHERE tenant_id=NEW.tenant_id AND id=NEW.company_id;
  IF company_currency IS NULL THEN
    RAISE EXCEPTION 'Cost transaction company or functional currency is missing';
  END IF;

  NEW.functional_currency_code:=company_currency;
  IF NEW.source_currency_code IS NULL OR btrim(NEW.source_currency_code)='' THEN
    NEW.source_currency_code:=company_currency;
  END IF;
  IF NEW.source_amount IS NULL THEN
    NEW.source_amount:=NEW.amount;
  END IF;

  IF NOT EXISTS(
       SELECT 1 FROM company_currencies
        WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id
          AND currency_code=NEW.source_currency_code AND is_active
     ) OR NOT EXISTS(
       SELECT 1 FROM company_currencies
        WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id
          AND currency_code=company_currency AND is_active
     ) THEN
    RAISE EXCEPTION 'Source and functional currencies must both be active for the company';
  END IF;

  IF NEW.source_currency_code=company_currency THEN
    IF NEW.fx_rate_quote_id IS NOT NULL
       OR (NEW.applied_exchange_rate IS NOT NULL AND NEW.applied_exchange_rate<>1)
       OR NEW.amount IS DISTINCT FROM NEW.source_amount THEN
      RAISE EXCEPTION 'Functional-currency cost must use a unit rate and no FX quote';
    END IF;
    NEW.applied_exchange_rate:=1;
    NEW.fx_rate_quote_id:=NULL;
  ELSE
    IF NEW.fx_rate_quote_id IS NULL THEN
      RAISE EXCEPTION 'Foreign-currency cost requires an immutable FX quote';
    END IF;
    SELECT exchange_rate,effective_at
      INTO quote_rate,quote_effective_at
      FROM exchange_rate_quotes
     WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id
       AND id=NEW.fx_rate_quote_id
       AND base_currency=NEW.source_currency_code
       AND quote_currency=company_currency;
    IF quote_rate IS NULL OR quote_effective_at >= ((NEW.transaction_date+1)::timestamp AT TIME ZONE 'UTC') THEN
      RAISE EXCEPTION 'FX quote must match the source/functional currency pair and be effective by transaction date';
    END IF;
    IF NEW.applied_exchange_rate IS NOT NULL AND NEW.applied_exchange_rate<>quote_rate THEN
      RAISE EXCEPTION 'Applied FX rate must equal the selected immutable quote';
    END IF;
    NEW.applied_exchange_rate:=quote_rate;
    IF NEW.amount IS DISTINCT FROM round(NEW.source_amount*quote_rate,8) THEN
      RAISE EXCEPTION 'Functional amount does not reconcile to source amount and FX quote';
    END IF;
  END IF;

  RETURN NEW;
END $$;

-- Item-specific, effective-dated conversions avoid assuming that all units
-- sharing a label have a universal conversion (e.g. carton-to-piece varies by item).
CREATE TABLE inventory_item_unit_conversions(
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  tenant_id uuid NOT NULL,
  company_id uuid NOT NULL,
  item_id uuid NOT NULL,
  from_unit_code varchar(24) NOT NULL,
  to_unit_code varchar(24) NOT NULL,
  conversion_factor numeric(28,12) NOT NULL,
  effective_from date NOT NULL,
  effective_to date,
  source_reference varchar(160) NOT NULL,
  created_by uuid NOT NULL,
  created_at timestamptz NOT NULL DEFAULT now(),
  CONSTRAINT fk_item_uom_conversion_item
    FOREIGN KEY(tenant_id,company_id,item_id)
    REFERENCES inventory_items(tenant_id,company_id,id),
  CONSTRAINT uq_item_uom_conversion_id UNIQUE(tenant_id,company_id,id),
  CONSTRAINT uq_item_uom_conversion_start
    UNIQUE(tenant_id,company_id,item_id,from_unit_code,to_unit_code,effective_from),
  CONSTRAINT ck_item_uom_conversion_codes
    CHECK(length(btrim(from_unit_code)) BETWEEN 1 AND 24
      AND length(btrim(to_unit_code)) BETWEEN 1 AND 24
      AND from_unit_code<>to_unit_code),
  CONSTRAINT ck_item_uom_conversion_factor CHECK(conversion_factor>0),
  CONSTRAINT ck_item_uom_conversion_dates
    CHECK(effective_to IS NULL OR effective_to>effective_from),
  CONSTRAINT ck_item_uom_conversion_source
    CHECK(length(btrim(source_reference)) BETWEEN 1 AND 160)
);
CREATE INDEX ix_item_uom_conversion_effective
 ON inventory_item_unit_conversions(tenant_id,company_id,item_id,from_unit_code,effective_from DESC);

ALTER TABLE inventory_item_unit_conversions ENABLE ROW LEVEL SECURITY;
ALTER TABLE inventory_item_unit_conversions FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_item_uom_conversions ON inventory_item_unit_conversions
 USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid)
 WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
GRANT SELECT,INSERT ON TABLE inventory_item_unit_conversions TO samaneh_runtime;

INSERT INTO authorization_permissions(permission_code,description) VALUES
 ('INVENTORY_UOM_CONVERSION_READ','مشاهده ضرایب تبدیل واحد اقلام'),
 ('INVENTORY_UOM_CONVERSION_MANAGE','تعریف ضرایب تبدیل واحد اقلام با تاریخ اعتبار و مستند')
ON CONFLICT(permission_code) DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code)
 SELECT 'FINANCE_ADMIN',permission_code
   FROM authorization_permissions
  WHERE permission_code IN('INVENTORY_UOM_CONVERSION_READ','INVENTORY_UOM_CONVERSION_MANAGE')
ON CONFLICT DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code) VALUES
 ('FINANCE_VIEWER','INVENTORY_UOM_CONVERSION_READ'),
 ('FINANCE_ACCOUNTANT','INVENTORY_UOM_CONVERSION_READ')
ON CONFLICT DO NOTHING;

CREATE OR REPLACE FUNCTION guard_inventory_item_unit_conversion()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  stock_unit varchar(24);
  overlap_found boolean;
BEGIN
  IF TG_OP<>'INSERT' THEN
    RAISE EXCEPTION 'Item unit conversions are append-only; corrections require a new effective-dated row';
  END IF;

  SELECT unit_code INTO stock_unit
    FROM inventory_items
   WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id AND id=NEW.item_id
   FOR UPDATE;
  IF stock_unit IS NULL OR NEW.to_unit_code<>stock_unit THEN
    RAISE EXCEPTION 'Conversion target must equal the inventory item stock unit';
  END IF;

  SELECT EXISTS(
    SELECT 1 FROM inventory_item_unit_conversions x
     WHERE x.tenant_id=NEW.tenant_id AND x.company_id=NEW.company_id
       AND x.item_id=NEW.item_id
       AND x.from_unit_code=NEW.from_unit_code
       AND x.to_unit_code=NEW.to_unit_code
       AND daterange(x.effective_from,coalesce(x.effective_to,'infinity'::date),'[)')
           && daterange(NEW.effective_from,coalesce(NEW.effective_to,'infinity'::date),'[)')
  ) INTO overlap_found;
  IF overlap_found THEN
    RAISE EXCEPTION 'Item unit conversion effective periods cannot overlap';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER trg_item_uom_conversion_guard
 BEFORE INSERT OR UPDATE OR DELETE ON inventory_item_unit_conversions
 FOR EACH ROW EXECUTE FUNCTION guard_inventory_item_unit_conversion();

ALTER TABLE production_material_consumption_lines
  ADD COLUMN entered_quantity numeric(28,8),
  ADD COLUMN entered_unit_code varchar(24),
  ADD COLUMN conversion_factor numeric(28,12),
  ADD COLUMN unit_conversion_id uuid,
  ADD COLUMN functional_currency_code varchar(3);

ALTER TABLE production_material_consumption_lines DISABLE TRIGGER trg_prod_material_line_append_only;
UPDATE production_material_consumption_lines l
   SET entered_quantity=l.quantity,
       entered_unit_code=i.unit_code,
       conversion_factor=1,
       functional_currency_code=c.functional_currency
  FROM production_order_materials m
  JOIN inventory_items i
    ON i.tenant_id=m.tenant_id AND i.company_id=m.company_id AND i.id=m.material_item_id
  JOIN companies c ON c.tenant_id=m.tenant_id AND c.id=m.company_id
 WHERE m.tenant_id=l.tenant_id AND m.company_id=l.company_id
   AND m.production_order_id=l.production_order_id
   AND m.id=l.production_order_material_id;

ALTER TABLE production_material_consumption_lines ENABLE TRIGGER trg_prod_material_line_append_only;

ALTER TABLE production_material_consumption_lines
  ALTER COLUMN entered_quantity SET NOT NULL,
  ALTER COLUMN entered_unit_code SET NOT NULL,
  ALTER COLUMN conversion_factor SET NOT NULL,
  ALTER COLUMN functional_currency_code SET NOT NULL,
  ADD CONSTRAINT fk_prod_material_line_uom_conversion
    FOREIGN KEY(tenant_id,company_id,unit_conversion_id)
    REFERENCES inventory_item_unit_conversions(tenant_id,company_id,id),
  ADD CONSTRAINT fk_prod_material_line_functional_currency
    FOREIGN KEY(tenant_id,company_id,functional_currency_code)
    REFERENCES company_currencies(tenant_id,company_id,currency_code),
  ADD CONSTRAINT ck_prod_material_line_uom_values
    CHECK(entered_quantity>0 AND conversion_factor>0
      AND quantity=round(entered_quantity*conversion_factor,8));

CREATE OR REPLACE FUNCTION guard_production_material_consumption_units()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  stock_unit varchar(24);
  company_currency varchar(3);
  document_date date;
  expected_factor numeric(28,12);
  expected_conversion_id uuid;
BEGIN
  IF TG_OP<>'INSERT' THEN
    RAISE EXCEPTION 'Production material consumption records are append-only';
  END IF;

  SELECT i.unit_code,c.functional_currency,d.document_date
    INTO stock_unit,company_currency,document_date
    FROM production_order_materials m
    JOIN inventory_items i
      ON i.tenant_id=m.tenant_id AND i.company_id=m.company_id AND i.id=m.material_item_id
    JOIN companies c ON c.tenant_id=m.tenant_id AND c.id=m.company_id
    JOIN inventory_documents d
      ON d.tenant_id=NEW.tenant_id AND d.company_id=NEW.company_id AND d.id=NEW.inventory_document_id
   WHERE m.tenant_id=NEW.tenant_id AND m.company_id=NEW.company_id
     AND m.production_order_id=NEW.production_order_id
     AND m.id=NEW.production_order_material_id
     ;
  IF stock_unit IS NULL OR company_currency IS NULL OR document_date IS NULL THEN
    RAISE EXCEPTION 'Consumption line must reference a valid posted inventory document and production material';
  END IF;

  IF NEW.entered_unit_code IS NULL OR btrim(NEW.entered_unit_code)='' THEN
    NEW.entered_unit_code:=stock_unit;
  END IF;
  IF NEW.entered_quantity IS NULL THEN
    NEW.entered_quantity:=NEW.quantity;
  END IF;
  NEW.functional_currency_code:=company_currency;

  IF NEW.entered_unit_code=stock_unit THEN
    expected_factor:=1;
    expected_conversion_id:=NULL;
  ELSE
    SELECT x.conversion_factor,x.id
      INTO expected_factor,expected_conversion_id
      FROM inventory_item_unit_conversions x
     WHERE x.tenant_id=NEW.tenant_id AND x.company_id=NEW.company_id
       AND x.item_id=(SELECT material_item_id FROM production_order_materials
                       WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id
                         AND production_order_id=NEW.production_order_id
                         AND id=NEW.production_order_material_id)
       AND x.from_unit_code=NEW.entered_unit_code
       AND x.to_unit_code=stock_unit
       AND x.effective_from<=document_date
       AND (x.effective_to IS NULL OR document_date<x.effective_to)
     ORDER BY x.effective_from DESC
     LIMIT 1;
    IF expected_factor IS NULL THEN
      RAISE EXCEPTION 'No effective item-specific conversion exists for entered unit on inventory document date';
    END IF;
  END IF;

  IF NEW.conversion_factor IS NOT NULL AND NEW.conversion_factor<>expected_factor THEN
    RAISE EXCEPTION 'Supplied unit conversion factor differs from the effective approved item conversion';
  END IF;
  IF NEW.unit_conversion_id IS NOT NULL AND NEW.unit_conversion_id IS DISTINCT FROM expected_conversion_id THEN
    RAISE EXCEPTION 'Supplied unit conversion reference is not the effective item conversion';
  END IF;

  NEW.conversion_factor:=expected_factor;
  NEW.unit_conversion_id:=expected_conversion_id;
  IF NEW.quantity IS DISTINCT FROM round(NEW.entered_quantity*expected_factor,8) THEN
    RAISE EXCEPTION 'Base inventory quantity does not reconcile to entered quantity and conversion factor';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER trg_prod_material_consumption_units
 BEFORE INSERT ON production_material_consumption_lines
 FOR EACH ROW EXECUTE FUNCTION guard_production_material_consumption_units();

-- The consumption API builds and posts the issue document in one transaction.
-- Defer the posted-state assertion until commit so the line can be staged first.
CREATE OR REPLACE FUNCTION require_posted_production_consumption_document()
RETURNS trigger LANGUAGE plpgsql AS $function$
DECLARE document_status_value varchar(12);
BEGIN
  SELECT document_status INTO document_status_value
    FROM inventory_documents
   WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id
     AND id=NEW.inventory_document_id;
  IF document_status_value IS DISTINCT FROM 'POSTED' THEN
    RAISE EXCEPTION 'Production material consumption requires its source inventory document to be POSTED at commit';
  END IF;
  RETURN NEW;
END $function$;
CREATE CONSTRAINT TRIGGER trg_prod_consumption_document_posted
 AFTER INSERT ON production_material_consumption_lines
 DEFERRABLE INITIALLY DEFERRED
 FOR EACH ROW EXECUTE FUNCTION require_posted_production_consumption_document();

ALTER TABLE production_wip_batches
  ADD COLUMN functional_currency_code varchar(3);
ALTER TABLE production_wip_batches DISABLE TRIGGER trg_prod_wip_batch_guard;
UPDATE production_wip_batches b
   SET functional_currency_code=c.functional_currency
  FROM companies c
 WHERE c.tenant_id=b.tenant_id AND c.id=b.company_id;
ALTER TABLE production_wip_batches ENABLE TRIGGER trg_prod_wip_batch_guard;
ALTER TABLE production_wip_batches
  ALTER COLUMN functional_currency_code SET NOT NULL,
  ADD CONSTRAINT fk_prod_wip_functional_currency
    FOREIGN KEY(tenant_id,company_id,functional_currency_code)
    REFERENCES company_currencies(tenant_id,company_id,currency_code);

CREATE OR REPLACE FUNCTION guard_production_wip_functional_currency()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE company_currency varchar(3);
BEGIN
  SELECT functional_currency INTO company_currency
    FROM companies WHERE tenant_id=NEW.tenant_id AND id=NEW.company_id;
  IF company_currency IS NULL THEN
    RAISE EXCEPTION 'WIP batch company functional currency is missing';
  END IF;
  IF TG_OP='INSERT' THEN
    IF NEW.functional_currency_code IS NOT NULL
       AND NEW.functional_currency_code<>company_currency THEN
      RAISE EXCEPTION 'WIP batch must use the company functional currency';
    END IF;
    NEW.functional_currency_code:=company_currency;
  ELSIF NEW.functional_currency_code IS DISTINCT FROM OLD.functional_currency_code
        OR NEW.functional_currency_code<>company_currency THEN
    RAISE EXCEPTION 'WIP batch functional currency snapshot is immutable';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER trg_prod_wip_functional_currency
 BEFORE INSERT OR UPDATE OF functional_currency_code ON production_wip_batches
 FOR EACH ROW EXECUTE FUNCTION guard_production_wip_functional_currency();

COMMIT;

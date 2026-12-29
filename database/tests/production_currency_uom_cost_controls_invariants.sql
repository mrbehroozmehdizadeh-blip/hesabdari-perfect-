-- Batch 42: production costing currency and item-specific UOM provenance invariants.
BEGIN;

DO $$
DECLARE
  cost_guard text;
  uom_guard text;
  wip_guard text;
BEGIN
  IF NOT EXISTS(
    SELECT 1 FROM information_schema.columns
     WHERE table_schema='public' AND table_name='cost_transactions'
       AND column_name='source_currency_code'
  ) OR NOT EXISTS(
    SELECT 1 FROM information_schema.columns
     WHERE table_schema='public' AND table_name='cost_transactions'
       AND column_name='source_amount'
  ) OR NOT EXISTS(
    SELECT 1 FROM information_schema.columns
     WHERE table_schema='public' AND table_name='cost_transactions'
       AND column_name='functional_currency_code'
  ) OR NOT EXISTS(
    SELECT 1 FROM information_schema.columns
     WHERE table_schema='public' AND table_name='cost_transactions'
       AND column_name='fx_rate_quote_id'
  ) OR NOT EXISTS(
    SELECT 1 FROM information_schema.columns
     WHERE table_schema='public' AND table_name='cost_transactions'
       AND column_name='applied_exchange_rate'
  ) THEN
    RAISE EXCEPTION 'Cost transaction source/functional currency provenance columns are incomplete';
  END IF;

  IF NOT EXISTS(
    SELECT 1 FROM pg_constraint WHERE conname='fk_cost_tx_fx_quote'
  ) OR NOT EXISTS(
    SELECT 1 FROM pg_constraint WHERE conname='ck_cost_tx_fx_values'
  ) THEN
    RAISE EXCEPTION 'Cost transaction FX quote or reconciliation constraints are missing';
  END IF;

  SELECT pg_get_functiondef(p.oid) INTO cost_guard
    FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace
   WHERE n.nspname='public' AND p.proname='guard_cost_transaction_insert';
  IF cost_guard IS NULL
     OR position('app.cost_transaction_posting' IN cost_guard)=0
     OR position('company_currency' IN cost_guard)=0
     OR position('fx_rate_quote_id' IN cost_guard)=0
     OR position('source_amount*quote_rate' IN cost_guard)=0
     OR position('quote_effective_at' IN cost_guard)=0 THEN
    RAISE EXCEPTION 'Cost transaction FX provenance guard is incomplete';
  END IF;

  IF NOT EXISTS(
    SELECT 1 FROM information_schema.tables
     WHERE table_schema='public' AND table_name='inventory_item_unit_conversions'
  ) OR NOT EXISTS(
    SELECT 1 FROM pg_policies
     WHERE schemaname='public' AND tablename='inventory_item_unit_conversions'
       AND policyname='tenant_item_uom_conversions'
  ) THEN
    RAISE EXCEPTION 'Tenant-scoped item-specific UOM conversion table is missing';
  END IF;

  IF NOT EXISTS(
    SELECT 1 FROM pg_trigger
     WHERE tgname='trg_item_uom_conversion_guard'
       AND NOT tgisinternal AND tgenabled<>'D'
  ) OR NOT EXISTS(
    SELECT 1 FROM pg_trigger
     WHERE tgname='trg_prod_material_consumption_units'
       AND NOT tgisinternal AND tgenabled<>'D'
  ) THEN
    RAISE EXCEPTION 'Effective-dated UOM conversion guards are missing';
  END IF;

  IF NOT EXISTS(
    SELECT 1 FROM pg_trigger
     WHERE tgname='trg_prod_consumption_document_posted'
       AND NOT tgisinternal AND tgenabled<>'D'
       AND tgdeferrable AND tginitdeferred
  ) THEN
    RAISE EXCEPTION 'Consumption source document must be verified as posted at transaction commit';
  END IF;

  SELECT pg_get_functiondef(p.oid) INTO uom_guard
    FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace
   WHERE n.nspname='public' AND p.proname='guard_production_material_consumption_units';
  IF uom_guard IS NULL
     OR position('document_date' IN uom_guard)=0
     OR position('effective_from' IN uom_guard)=0
     OR position('effective_to' IN uom_guard)=0
     OR position('round(NEW.entered_quantity*expected_factor,8)' IN uom_guard)=0 THEN
    RAISE EXCEPTION 'Production consumption UOM normalization guard is incomplete';
  END IF;

  IF NOT EXISTS(
    SELECT 1 FROM information_schema.columns
     WHERE table_schema='public' AND table_name='production_wip_batches'
       AND column_name='functional_currency_code'
  ) OR NOT EXISTS(
    SELECT 1 FROM pg_trigger
     WHERE tgname='trg_prod_wip_functional_currency'
       AND NOT tgisinternal AND tgenabled<>'D'
  ) THEN
    RAISE EXCEPTION 'WIP functional-currency snapshot guard is missing';
  END IF;

  SELECT pg_get_functiondef(p.oid) INTO wip_guard
    FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace
   WHERE n.nspname='public' AND p.proname='guard_production_wip_functional_currency';
  IF wip_guard IS NULL
     OR position('company_currency' IN wip_guard)=0
     OR position('functional_currency_code' IN wip_guard)=0 THEN
    RAISE EXCEPTION 'WIP currency must be fixed to the company functional currency';
  END IF;
END $$;

DO $$
DECLARE
  t uuid:=gen_random_uuid();
  c uuid:=gen_random_uuid();
  item uuid:=gen_random_uuid();
  actor uuid:=gen_random_uuid();
  blocked boolean;
BEGIN
  INSERT INTO tenants(id,tenant_code,display_name)
  VALUES(t,'UOM-'||replace(t::text,'-',''),'UOM conversion invariant test');
  PERFORM set_config('app.tenant_id',t::text,true);

  INSERT INTO companies(id,tenant_id,company_code,legal_name,functional_currency)
  VALUES(c,t,'UOM-TEST','UOM test company','IRR');

  INSERT INTO inventory_items(id,tenant_id,company_id,item_code,item_name,unit_code,created_by)
  VALUES(item,t,c,'UOM-ITEM','UOM test item','EA',actor);

  INSERT INTO inventory_item_unit_conversions(
    tenant_id,company_id,item_id,from_unit_code,to_unit_code,
    conversion_factor,effective_from,effective_to,source_reference,created_by
  ) VALUES(t,c,item,'BOX','EA',12,'2026-01-01','2027-01-01','TEST-UOM-001',actor);

  IF NOT EXISTS(
    SELECT 1 FROM inventory_item_unit_conversions
     WHERE tenant_id=t AND company_id=c AND item_id=item
       AND from_unit_code='BOX' AND to_unit_code='EA'
       AND conversion_factor=12
  ) THEN
    RAISE EXCEPTION 'Valid item-specific conversion was not stored';
  END IF;

  blocked:=false;
  BEGIN
    INSERT INTO inventory_item_unit_conversions(
      tenant_id,company_id,item_id,from_unit_code,to_unit_code,
      conversion_factor,effective_from,effective_to,source_reference,created_by
    ) VALUES(t,c,item,'BOX','EA',10,'2026-06-01','2027-06-01','TEST-UOM-OVERLAP',actor);
  EXCEPTION WHEN raise_exception THEN
    blocked:=true;
  END;
  IF NOT blocked THEN
    RAISE EXCEPTION 'Overlapping effective conversion periods were accepted';
  END IF;

  blocked:=false;
  BEGIN
    INSERT INTO inventory_item_unit_conversions(
      tenant_id,company_id,item_id,from_unit_code,to_unit_code,
      conversion_factor,effective_from,effective_to,source_reference,created_by
    ) VALUES(t,c,item,'BOX','KG',10,'2027-01-01','2028-01-01','TEST-UOM-WRONG-TARGET',actor);
  EXCEPTION WHEN raise_exception THEN
    blocked:=true;
  END;
  IF NOT blocked THEN
    RAISE EXCEPTION 'Conversion to a non-stock unit was accepted';
  END IF;

  blocked:=false;
  BEGIN
    UPDATE inventory_item_unit_conversions
       SET conversion_factor=13
     WHERE tenant_id=t AND company_id=c AND item_id=item;
  EXCEPTION WHEN raise_exception THEN
    blocked:=true;
  END;
  IF NOT blocked THEN
    RAISE EXCEPTION 'An approved item unit conversion was mutable';
  END IF;
END $$;

ROLLBACK;

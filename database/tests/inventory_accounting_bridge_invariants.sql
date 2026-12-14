-- Rollback-only inventory account mapping and class guards.
BEGIN;
DO $$
DECLARE t uuid:=gen_random_uuid(); c uuid:=gen_random_uuid();
        asset_root uuid:=gen_random_uuid(); liability_root uuid:=gen_random_uuid(); expense_root uuid:=gen_random_uuid();
        asset_account uuid:=gen_random_uuid(); wrong_asset_account uuid:=gen_random_uuid(); liability_account uuid:=gen_random_uuid(); expense_account uuid:=gen_random_uuid();
BEGIN
 INSERT INTO tenants(id,tenant_code,display_name) VALUES(t,'INV-MAP-'||replace(t::text,'-',''),'Inventory mapping test');
 INSERT INTO companies(id,tenant_id,company_code,legal_name,functional_currency) VALUES(c,t,'INV-MAP','Inventory mapping test company','IRR');
 INSERT INTO accounts(id,tenant_id,company_id,account_code,account_name,account_level,account_class,normal_balance,is_postable)
 VALUES(asset_root,t,c,'A-ROOT','دارایی',1,'ASSET','DEBIT',false),
       (liability_root,t,c,'L-ROOT','بدهی',1,'LIABILITY','CREDIT',false),
       (expense_root,t,c,'E-ROOT','هزینه',1,'EXPENSE','DEBIT',false);
 INSERT INTO accounts(id,tenant_id,company_id,parent_account_id,account_code,account_name,account_level,account_class,normal_balance,is_postable)
 VALUES(asset_account,t,c,asset_root,'A-INV','موجودی کالا',2,'ASSET','DEBIT',true),
       (wrong_asset_account,t,c,asset_root,'A-OTHER','دارایی دیگر',2,'ASSET','DEBIT',true),
       (liability_account,t,c,liability_root,'L-GRNI','رسید دریافت‌نشده',2,'LIABILITY','CREDIT',true),
       (expense_account,t,c,expense_root,'E-COGS','بهای تمام‌شده',2,'EXPENSE','DEBIT',true);
 INSERT INTO inventory_account_mappings(tenant_id,company_id,mapping_role,account_id,created_by,updated_by)
 VALUES(t,c,'INVENTORY_ASSET',asset_account,gen_random_uuid(),gen_random_uuid()),
       (t,c,'INVENTORY_RECEIPT_CLEARING',liability_account,gen_random_uuid(),gen_random_uuid()),
       (t,c,'INVENTORY_COGS',expense_account,gen_random_uuid(),gen_random_uuid());
 IF (SELECT count(*) FROM inventory_account_mappings WHERE tenant_id=t AND company_id=c)<>3 THEN
  RAISE EXCEPTION 'Inventory mapping setup failed';
 END IF;
 BEGIN
  INSERT INTO inventory_account_mappings(tenant_id,company_id,mapping_role,account_id,created_by,updated_by)
  VALUES(t,c,'INVENTORY_COGS',wrong_asset_account,gen_random_uuid(),gen_random_uuid());
  RAISE EXCEPTION 'Inventory mapping account-class guard did not fire';
 EXCEPTION WHEN raise_exception THEN
  IF SQLERRM='Inventory mapping account-class guard did not fire' THEN RAISE; END IF;
 END;
END $$;
ROLLBACK;

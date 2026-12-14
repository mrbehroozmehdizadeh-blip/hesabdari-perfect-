-- Rollback-only checks for invoice integrity, payment caps and aging source data.
BEGIN;
DO $$
DECLARE t uuid:=gen_random_uuid(); c uuid:=gen_random_uuid(); p uuid:=gen_random_uuid(); inv uuid:=gen_random_uuid();
BEGIN
 INSERT INTO tenants(tenant_code,display_name) VALUES('INV-'||replace(t::text,'-',''),'Invoice test') RETURNING id INTO t;
 INSERT INTO companies(id,tenant_id,company_code,legal_name,functional_currency) VALUES(c,t,'INV','Invoice test company','IRR');
 INSERT INTO business_partners(id,tenant_id,company_id,partner_code,display_name,partner_type,created_by)
 VALUES(p,t,c,'CUST-INV','Invoice customer','CUSTOMER',gen_random_uuid());
 INSERT INTO invoice_documents(id,tenant_id,company_id,partner_id,invoice_type,invoice_number,invoice_date,due_date,currency_code,subtotal,discount_total,tax_total,grand_total,created_by)
 VALUES(inv,t,c,p,'SALE','S-001',CURRENT_DATE-20,CURRENT_DATE-5,'IRR',1000,0,100,1100,gen_random_uuid());
 INSERT INTO invoice_lines(tenant_id,company_id,invoice_id,line_number,description,quantity,unit_price,discount_amount,tax_rate,tax_amount,line_total)
 VALUES(t,c,inv,1,'Test item',1,1000,0,10,100,1100);
 INSERT INTO invoice_settlements(tenant_id,company_id,invoice_id,settlement_date,amount,created_by)
 VALUES(t,c,inv,CURRENT_DATE-2,400,gen_random_uuid());
 BEGIN
  INSERT INTO invoice_settlements(tenant_id,company_id,invoice_id,settlement_date,amount,created_by)
  VALUES(t,c,inv,CURRENT_DATE,701,gen_random_uuid());
  RAISE EXCEPTION 'Over-settlement unexpectedly accepted';
 EXCEPTION WHEN raise_exception THEN
  IF SQLERRM='Over-settlement unexpectedly accepted' THEN RAISE; END IF;
 END;
 BEGIN
  UPDATE invoice_documents SET grand_total=1200 WHERE id=inv;
  RAISE EXCEPTION 'Issued invoice unexpectedly mutable';
 EXCEPTION WHEN raise_exception THEN
  IF SQLERRM='Issued invoice unexpectedly mutable' THEN RAISE; END IF;
 END;
 IF (SELECT grand_total-coalesce((SELECT sum(amount) FROM invoice_settlements WHERE invoice_id=inv),0) FROM invoice_documents WHERE id=inv)<>700 THEN
  RAISE EXCEPTION 'Outstanding balance calculation is inconsistent';
 END IF;
END $$;
ROLLBACK;

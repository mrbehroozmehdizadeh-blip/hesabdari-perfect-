-- Rollback-only checks for cheque-to-invoice settlement allocation and exposure integrity.
BEGIN;
DO $$
DECLARE t uuid:=gen_random_uuid(); c uuid:=gen_random_uuid(); p uuid:=gen_random_uuid();
 inv uuid:=gen_random_uuid(); ins uuid:=gen_random_uuid(); sid uuid:=gen_random_uuid();
BEGIN
 INSERT INTO tenants(tenant_code,display_name) VALUES('ALLOC-'||replace(t::text,'-',''),'Allocation test') RETURNING id INTO t;
 INSERT INTO companies(id,tenant_id,company_code,legal_name,functional_currency) VALUES(c,t,'ALC','Allocation test','IRR');
 INSERT INTO business_partners(id,tenant_id,company_id,partner_code,display_name,partner_type,created_by)
 VALUES(p,t,c,'CUST-A','Allocation customer','CUSTOMER',gen_random_uuid());
 INSERT INTO invoice_documents(id,tenant_id,company_id,partner_id,invoice_type,invoice_number,invoice_date,due_date,currency_code,subtotal,discount_total,tax_total,grand_total,created_by)
 VALUES(inv,t,c,p,'SALE','A-001',CURRENT_DATE,CURRENT_DATE+10,'IRR',1000,0,0,1000,gen_random_uuid());
 INSERT INTO invoice_settlements(id,tenant_id,company_id,invoice_id,settlement_date,amount,created_by)
 VALUES(sid,t,c,inv,CURRENT_DATE,600,gen_random_uuid());
 INSERT INTO treasury_instruments(id,tenant_id,company_id,partner_id,instrument_type,instrument_number,bank_name,issue_date,due_date,amount,currency_code,instrument_status,created_by)
 VALUES(ins,t,c,p,'RECEIVED','CHQ-A1','Test Bank',CURRENT_DATE,CURRENT_DATE+5,500,'IRR','RECEIVED',gen_random_uuid());
 INSERT INTO treasury_instrument_invoice_allocations(tenant_id,company_id,instrument_id,invoice_id,settlement_id,amount,created_by)
 VALUES(t,c,ins,inv,sid,600,gen_random_uuid());
 RAISE EXCEPTION 'Allocation exceeding instrument value unexpectedly accepted';
EXCEPTION WHEN raise_exception THEN
 IF SQLERRM='Allocation exceeding instrument value unexpectedly accepted' THEN RAISE; END IF;
END $$;
ROLLBACK;

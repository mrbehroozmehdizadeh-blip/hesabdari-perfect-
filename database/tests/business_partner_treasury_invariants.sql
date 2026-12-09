-- Rollback-only checks for business partner and treasury instrument invariants.
BEGIN;
DO $$
DECLARE t uuid:=gen_random_uuid(); c uuid:=gen_random_uuid(); p uuid:=gen_random_uuid(); i uuid:=gen_random_uuid();
BEGIN
 INSERT INTO tenants(tenant_code,display_name) VALUES('TEST-'||replace(t::text,'-',''),'Treasury invariant test') RETURNING id INTO t;
 INSERT INTO companies(id,tenant_id,company_code,legal_name,functional_currency)
 VALUES(c,t,'TST','Treasury test company','IRR');
 INSERT INTO business_partners(id,tenant_id,company_id,partner_code,display_name,partner_type,created_by)
 VALUES(p,t,c,'CUST-1','Test customer','CUSTOMER',gen_random_uuid());
 INSERT INTO treasury_instruments(id,tenant_id,company_id,partner_id,instrument_type,instrument_number,bank_name,issue_date,due_date,amount,currency_code,instrument_status,created_by)
 VALUES(i,t,c,p,'RECEIVED','CHK-1','Test Bank',CURRENT_DATE,CURRENT_DATE+7,1000,'IRR','RECEIVED',gen_random_uuid());
 UPDATE treasury_instruments SET instrument_status='DEPOSITED' WHERE id=i;
 BEGIN
  UPDATE treasury_instruments SET instrument_status='PAID' WHERE id=i;
  RAISE EXCEPTION 'Invalid direction/status transition unexpectedly succeeded';
 EXCEPTION WHEN raise_exception THEN
  IF SQLERRM='Invalid direction/status transition unexpectedly succeeded' THEN RAISE; END IF;
 END;
 BEGIN
  UPDATE treasury_instruments SET amount=2000 WHERE id=i;
  RAISE EXCEPTION 'Immutable source amount unexpectedly changed';
 EXCEPTION WHEN raise_exception THEN
  IF SQLERRM='Immutable source amount unexpectedly changed' THEN RAISE; END IF;
 END;
 BEGIN
  INSERT INTO treasury_instruments(tenant_id,company_id,partner_id,instrument_type,instrument_number,bank_name,issue_date,due_date,amount,currency_code,instrument_status,created_by)
  VALUES(t,c,p,'RECEIVED','BAD-DATE','Test Bank',CURRENT_DATE,CURRENT_DATE-1,1000,'IRR','RECEIVED',gen_random_uuid());
  RAISE EXCEPTION 'Invalid due date unexpectedly accepted';
 EXCEPTION WHEN check_violation THEN NULL;
 END;
END $$;
ROLLBACK;

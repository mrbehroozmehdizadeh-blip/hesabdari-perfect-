-- Rollback-only checks for valid allocations, face-value limits and matching references.
BEGIN;
DO $body$
DECLARE
 t uuid:=gen_random_uuid(); c uuid:=gen_random_uuid(); p uuid:=gen_random_uuid();
 inv uuid:=gen_random_uuid(); ins uuid:=gen_random_uuid(); sid1 uuid:=gen_random_uuid(); sid2 uuid:=gen_random_uuid();
 inv2 uuid:=gen_random_uuid(); ins2 uuid:=gen_random_uuid(); sid5 uuid:=gen_random_uuid(); allocation2 uuid:=gen_random_uuid();
 accepted_count integer;
 invoice_balance numeric(28,8); instrument_face numeric(28,8); expected_inflow numeric(28,8);
 reversal_count integer; blocked boolean:=false; sid3 uuid:=gen_random_uuid(); sid4 uuid:=gen_random_uuid();
 period_id uuid:=gen_random_uuid();
BEGIN
 INSERT INTO tenants(tenant_code,display_name) VALUES('ALLOC-'||replace(t::text,'-',''),'Allocation test') RETURNING id INTO t;
 INSERT INTO companies(id,tenant_id,company_code,legal_name,functional_currency)
 VALUES(c,t,'ALC-'||substr(replace(c::text,'-',''),1,8),'Allocation test','IRR');
 INSERT INTO business_partners(id,tenant_id,company_id,partner_code,display_name,partner_type,created_by)
 VALUES(p,t,c,'CUST-'||substr(replace(p::text,'-',''),1,8),'Allocation customer','CUSTOMER',gen_random_uuid());
 INSERT INTO invoice_documents(id,tenant_id,company_id,partner_id,invoice_type,invoice_number,invoice_date,due_date,currency_code,subtotal,discount_total,tax_total,grand_total,created_by)
 VALUES(inv,t,c,p,'SALE','A-001',CURRENT_DATE,CURRENT_DATE+10,'IRR',1000,0,0,1000,gen_random_uuid());
 INSERT INTO invoice_settlements(id,tenant_id,company_id,invoice_id,settlement_date,amount,created_by)
 VALUES(sid1,t,c,inv,CURRENT_DATE+5,400,gen_random_uuid()),(sid2,t,c,inv,CURRENT_DATE,200,gen_random_uuid());
 INSERT INTO treasury_instruments(id,tenant_id,company_id,partner_id,instrument_type,instrument_number,bank_name,issue_date,due_date,amount,currency_code,instrument_status,created_by)
 VALUES(ins,t,c,p,'RECEIVED','CHQ-'||substr(replace(ins::text,'-',''),1,8),'Test Bank',CURRENT_DATE,CURRENT_DATE+5,500,'IRR','RECEIVED',gen_random_uuid());

 -- A valid partial allocation must be accepted.
 INSERT INTO treasury_instrument_invoice_allocations(tenant_id,company_id,instrument_id,invoice_id,settlement_id,amount,created_by)
 VALUES(t,c,ins,inv,sid1,400,gen_random_uuid());
 SELECT count(*) INTO accepted_count FROM treasury_instrument_invoice_allocations
  WHERE tenant_id=t AND company_id=c AND instrument_id=ins;
 IF accepted_count<>1 THEN RAISE EXCEPTION 'Valid allocation was not persisted'; END IF;

 -- The invoice settlement reduces open receivables, while the full cheque remains a cash-flow item.
 SELECT i.grand_total-coalesce(sum(s.amount),0) INTO invoice_balance
  FROM invoice_documents i LEFT JOIN invoice_settlements s
   ON s.tenant_id=i.tenant_id AND s.company_id=i.company_id AND s.invoice_id=i.id
      AND (s.settlement_date<=CURRENT_DATE OR EXISTS (
          SELECT 1 FROM treasury_instrument_invoice_allocations a
           WHERE a.tenant_id=s.tenant_id AND a.company_id=s.company_id AND a.settlement_id=s.id
      ))
  WHERE i.tenant_id=t AND i.company_id=c AND i.id=inv
  GROUP BY i.id;
 SELECT amount INTO instrument_face FROM treasury_instruments
  WHERE tenant_id=t AND company_id=c AND id=ins;
 expected_inflow:=invoice_balance+instrument_face;
 IF invoice_balance<>400 OR instrument_face<>500 OR expected_inflow<>900 THEN
  RAISE EXCEPTION 'Cash forecast must count the open invoice balance plus the full linked instrument exactly once';
 END IF;

 -- A second allocation that would exceed the instrument face value must fail.
 BEGIN
  INSERT INTO treasury_instrument_invoice_allocations(tenant_id,company_id,instrument_id,invoice_id,settlement_id,amount,created_by)
  VALUES(t,c,ins,inv,sid2,200,gen_random_uuid());
  RAISE EXCEPTION 'Over-allocation unexpectedly accepted';
 EXCEPTION WHEN raise_exception THEN
  IF SQLERRM='Over-allocation unexpectedly accepted' THEN RAISE; END IF;
 END;

 SELECT count(*) INTO accepted_count FROM treasury_instrument_invoice_allocations
  WHERE tenant_id=t AND company_id=c AND instrument_id=ins;
 IF accepted_count<>1 THEN RAISE EXCEPTION 'Rejected allocation changed persisted allocation count'; END IF;

 -- Bouncing an allocated cheque must be blocked until its invoice settlement is reversed.
 BEGIN
  UPDATE treasury_instruments SET instrument_status='BOUNCED'
   WHERE tenant_id=t AND company_id=c AND id=ins;
 EXCEPTION WHEN raise_exception THEN
  blocked:=true;
 END;
 IF NOT blocked THEN RAISE EXCEPTION 'Allocated instrument was bounced without reversing its invoice allocation'; END IF;

 INSERT INTO treasury_instrument_invoice_allocation_reversals
  (tenant_id,company_id,allocation_id,amount,reason,created_by)
 SELECT tenant_id,company_id,id,amount,'Cheque returned by bank',gen_random_uuid()
  FROM treasury_instrument_invoice_allocations
  WHERE tenant_id=t AND company_id=c AND instrument_id=ins;

 UPDATE treasury_instruments SET instrument_status='BOUNCED'
  WHERE tenant_id=t AND company_id=c AND id=ins;

 SELECT i.grand_total-coalesce(sum(s.amount),0) INTO invoice_balance
  FROM invoice_documents i LEFT JOIN invoice_settlements s
   ON s.tenant_id=i.tenant_id AND s.company_id=i.company_id AND s.invoice_id=i.id
      AND (s.settlement_date<=CURRENT_DATE OR EXISTS (
          SELECT 1 FROM treasury_instrument_invoice_allocations a
           WHERE a.tenant_id=s.tenant_id AND a.company_id=s.company_id AND a.settlement_id=s.id
      ))
      AND NOT EXISTS (
          SELECT 1 FROM treasury_instrument_invoice_allocations a
          JOIN treasury_instrument_invoice_allocation_reversals r
            ON r.tenant_id=a.tenant_id AND r.company_id=a.company_id AND r.allocation_id=a.id
           WHERE a.tenant_id=s.tenant_id AND a.company_id=s.company_id AND a.settlement_id=s.id
      )
  WHERE i.tenant_id=t AND i.company_id=c AND i.id=inv
  GROUP BY i.id;
 SELECT count(*) INTO reversal_count FROM treasury_instrument_invoice_allocation_reversals
  WHERE tenant_id=t AND company_id=c;
 IF invoice_balance<>800 OR reversal_count<>1 THEN
  RAISE EXCEPTION 'Bounced cheque reversal must restore the allocated amount to open receivables';
 END IF;

 -- The reversed 400 settlement no longer consumes invoice capacity: the remaining 800 can be settled.
 INSERT INTO invoice_settlements(id,tenant_id,company_id,invoice_id,settlement_date,amount,created_by)
 VALUES(sid3,t,c,inv,CURRENT_DATE,800,gen_random_uuid());
 blocked:=false;
 BEGIN
  INSERT INTO invoice_settlements(id,tenant_id,company_id,invoice_id,settlement_date,amount,created_by)
  VALUES(sid4,t,c,inv,CURRENT_DATE,1,gen_random_uuid());
  RAISE EXCEPTION 'Over-settlement after reversal unexpectedly accepted';
 EXCEPTION WHEN raise_exception THEN
  IF SQLERRM<>'Settlement exceeds outstanding invoice balance' THEN RAISE; END IF;
  blocked:=true;
 END;
 IF NOT blocked THEN RAISE EXCEPTION 'Invoice settlement guard failed to reject excess amount after reversal'; END IF;

 -- A journal cannot be posted against a settlement that has already been reversed.
 INSERT INTO fiscal_periods(id,tenant_id,company_id,period_code,starts_on,ends_on)
 VALUES(period_id,t,c,'ALLOC-REVERSAL',CURRENT_DATE-1,CURRENT_DATE+30);
 blocked:=false;
 BEGIN
  INSERT INTO journal_entries(
   id,tenant_id,company_id,fiscal_period_id,entry_number,entry_date,currency_code,entry_status,
   description,idempotency_key,created_by,approved_by,posted_by,posted_at,
   submitted_by,submitted_at,approved_at,source_invoice_settlement_id)
  VALUES(
   gen_random_uuid(),t,c,period_id,'REV-POST-'||substr(replace(gen_random_uuid()::text,'-',''),1,8),
   CURRENT_DATE,'IRR','POSTED','Blocked reversed settlement journal',
   'REV-POST-'||substr(replace(gen_random_uuid()::text,'-',''),1,16),
   gen_random_uuid(),gen_random_uuid(),gen_random_uuid(),now(),
   gen_random_uuid(),now(),now(),sid1);
  RAISE EXCEPTION 'Journal posting for reversed settlement unexpectedly accepted';
 EXCEPTION WHEN raise_exception THEN
  IF SQLERRM<>'A journal for a reversed invoice settlement cannot be posted' THEN RAISE; END IF;
  blocked:=true;
 END;
 IF NOT blocked THEN RAISE EXCEPTION 'Reversed settlement journal posting guard did not fire'; END IF;

 -- An allocation cannot be reversed after its settlement journal has already been posted.
 INSERT INTO invoice_documents(id,tenant_id,company_id,partner_id,invoice_type,invoice_number,invoice_date,due_date,currency_code,subtotal,discount_total,tax_total,grand_total,created_by)
 VALUES(inv2,t,c,p,'SALE','A-002',CURRENT_DATE,CURRENT_DATE+10,'IRR',100,0,0,100,gen_random_uuid());
 INSERT INTO invoice_settlements(id,tenant_id,company_id,invoice_id,settlement_date,amount,created_by)
 VALUES(sid5,t,c,inv2,CURRENT_DATE,100,gen_random_uuid());
 INSERT INTO treasury_instruments(id,tenant_id,company_id,partner_id,instrument_type,instrument_number,bank_name,issue_date,due_date,amount,currency_code,instrument_status,created_by)
 VALUES(ins2,t,c,p,'RECEIVED','CHQ-'||substr(replace(ins2::text,'-',''),1,8),'Test Bank',CURRENT_DATE,CURRENT_DATE+5,100,'IRR','RECEIVED',gen_random_uuid());
 INSERT INTO treasury_instrument_invoice_allocations(id,tenant_id,company_id,instrument_id,invoice_id,settlement_id,amount,created_by)
 VALUES(allocation2,t,c,ins2,inv2,sid5,100,gen_random_uuid());
 INSERT INTO journal_entries(
  id,tenant_id,company_id,fiscal_period_id,entry_number,entry_date,currency_code,entry_status,
  description,idempotency_key,created_by,approved_by,posted_by,posted_at,
  submitted_by,submitted_at,approved_at,source_invoice_settlement_id)
 VALUES(
  gen_random_uuid(),t,c,period_id,'POSTED-SETTLE-'||substr(replace(gen_random_uuid()::text,'-',''),1,8),
  CURRENT_DATE,'IRR','POSTED','Existing posted settlement journal',
  'POSTED-SETTLE-'||substr(replace(gen_random_uuid()::text,'-',''),1,16),
  gen_random_uuid(),gen_random_uuid(),gen_random_uuid(),now(),
  gen_random_uuid(),now(),now(),sid5);

 blocked:=false;
 BEGIN
  INSERT INTO treasury_instrument_invoice_allocation_reversals
   (tenant_id,company_id,allocation_id,amount,reason,created_by)
  VALUES(t,c,allocation2,100,'Cheque return after posting',gen_random_uuid());
  RAISE EXCEPTION 'Reversal of posted settlement unexpectedly accepted';
 EXCEPTION WHEN raise_exception THEN
  IF SQLERRM<>'Reverse the posted settlement journal before reversing its cheque allocation' THEN RAISE; END IF;
  blocked:=true;
 END;
 IF NOT blocked THEN RAISE EXCEPTION 'Posted settlement journal did not protect its cheque allocation'; END IF;
 IF EXISTS(SELECT 1 FROM treasury_instrument_invoice_allocation_reversals WHERE tenant_id=t AND company_id=c AND allocation_id=allocation2) THEN
  RAISE EXCEPTION 'Blocked reversal left a partial reversal record';
 END IF;

 blocked:=false;
 BEGIN
  UPDATE treasury_instrument_invoice_allocation_reversals
     SET reason='tampered' WHERE tenant_id=t AND company_id=c;
 EXCEPTION WHEN raise_exception THEN
  blocked:=true;
 END;
 IF NOT blocked THEN RAISE EXCEPTION 'Allocation reversal record was mutable'; END IF;
END $body$;
ROLLBACK;

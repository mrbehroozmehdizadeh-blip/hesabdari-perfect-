-- Rollback-only inventory schema invariants. Executed against the fresh CI PostgreSQL database.
BEGIN;
DO $$
DECLARE t uuid:=gen_random_uuid(); c uuid:=gen_random_uuid(); w uuid; i uuid; d uuid; l uuid;
BEGIN
 INSERT INTO tenants(id,tenant_code,display_name) VALUES(t,'INV-TEST-'||replace(t::text,'-',''),'Inventory invariant test');
 INSERT INTO companies(id,tenant_id,company_code,legal_name,functional_currency) VALUES(c,t,'INV-TEST','Inventory invariant company','IRR');
 INSERT INTO inventory_warehouses(tenant_id,company_id,warehouse_code,warehouse_name,created_by)
 VALUES(t,c,'INV-TEST','Inventory test warehouse',gen_random_uuid()) RETURNING id INTO w;
 INSERT INTO inventory_items(tenant_id,company_id,item_code,item_name,unit_code,created_by)
 VALUES(t,c,'INV-ITEM-TEST','Inventory test item','EA',gen_random_uuid()) RETURNING id INTO i;
 INSERT INTO inventory_documents(tenant_id,company_id,document_number,document_type,document_date,source_warehouse_id,created_by)
 VALUES(t,c,'INV-DOC-TEST','RECEIPT',current_date,w,gen_random_uuid()) RETURNING id INTO d;
 INSERT INTO inventory_document_lines(tenant_id,company_id,document_id,line_number,item_id,quantity,unit_cost)
 VALUES(t,c,d,1,i,2,10) RETURNING id INTO l;
 INSERT INTO inventory_stock_balances(tenant_id,company_id,warehouse_id,item_id,quantity,average_unit_cost)
 VALUES(t,c,w,i,2,10);
 INSERT INTO inventory_stock_movements(tenant_id,company_id,warehouse_id,item_id,document_id,document_line_id,movement_type,quantity_delta,unit_cost,extended_cost,created_by)
 VALUES(t,c,w,i,d,l,'RECEIPT',2,10,20,gen_random_uuid());
 IF (SELECT quantity*average_unit_cost FROM inventory_stock_balances WHERE tenant_id=t AND company_id=c AND warehouse_id=w AND item_id=i)<>20 THEN
  RAISE EXCEPTION 'Inventory balance valuation invariant failed';
 END IF;
 BEGIN
  UPDATE inventory_stock_balances SET quantity=-1 WHERE tenant_id=t AND company_id=c AND warehouse_id=w AND item_id=i;
  RAISE EXCEPTION 'Inventory negative-stock constraint did not fire';
 EXCEPTION WHEN check_violation THEN NULL;
 END;
 BEGIN
  UPDATE inventory_stock_movements SET quantity_delta=3 WHERE tenant_id=t AND company_id=c AND document_id=d;
  RAISE EXCEPTION 'Inventory movement append-only guard did not fire';
 EXCEPTION WHEN raise_exception THEN
  IF SQLERRM='Inventory movement append-only guard did not fire' THEN RAISE; END IF;
 END;
 BEGIN
  UPDATE inventory_documents SET document_status='POSTED',posted_by=gen_random_uuid(),posted_at=now() WHERE tenant_id=t AND company_id=c AND id=d;
  UPDATE inventory_documents SET description='mutated' WHERE tenant_id=t AND company_id=c AND id=d;
  RAISE EXCEPTION 'Posted inventory document immutability guard did not fire';
 EXCEPTION WHEN raise_exception THEN
  IF SQLERRM='Posted inventory document immutability guard did not fire' THEN RAISE; END IF;
 END;
END $$;
ROLLBACK;

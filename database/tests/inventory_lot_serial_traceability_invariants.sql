-- Rollback-only lot/serial traceability and tenant-safe movement invariants.
BEGIN;
DO $$
DECLARE
 t uuid:=gen_random_uuid(); c uuid:=gen_random_uuid();
 w uuid; lot_item uuid; serial_item uuid; doc uuid;
 lot_line uuid; serial_line uuid; lot_movement uuid; serial_movement uuid;
 lot_id uuid; serial_id uuid; actor uuid:=gen_random_uuid(); blocked boolean;
BEGIN
 INSERT INTO tenants(id,tenant_code,display_name) VALUES(t,'TRACE-'||replace(t::text,'-',''),'Inventory traceability test');
 INSERT INTO companies(id,tenant_id,company_code,legal_name,functional_currency) VALUES(c,t,'TRACE','Traceability test company','IRR');
 INSERT INTO inventory_warehouses(tenant_id,company_id,warehouse_code,warehouse_name,created_by)
 VALUES(t,c,'TRACE-W','Traceability warehouse',actor) RETURNING id INTO w;
 INSERT INTO inventory_items(tenant_id,company_id,item_code,item_name,unit_code,tracking_mode,created_by)
 VALUES(t,c,'TRACE-LOT','Lot item','EA','LOT',actor) RETURNING id INTO lot_item;
 INSERT INTO inventory_items(tenant_id,company_id,item_code,item_name,unit_code,tracking_mode,created_by)
 VALUES(t,c,'TRACE-SERIAL','Serial item','EA','SERIAL',actor) RETURNING id INTO serial_item;
 INSERT INTO inventory_documents(tenant_id,company_id,document_number,document_type,document_date,source_warehouse_id,created_by)
 VALUES(t,c,'TRACE-DOC','RECEIPT',current_date,w,actor) RETURNING id INTO doc;
 INSERT INTO inventory_document_lines(tenant_id,company_id,document_id,line_number,item_id,quantity,unit_cost)
 VALUES(t,c,doc,1,lot_item,20,10) RETURNING id INTO lot_line;
 INSERT INTO inventory_document_lines(tenant_id,company_id,document_id,line_number,item_id,quantity,unit_cost)
 VALUES(t,c,doc,2,serial_item,1,100) RETURNING id INTO serial_line;

 INSERT INTO inventory_stock_movements(tenant_id,company_id,warehouse_id,item_id,document_id,document_line_id,movement_type,quantity_delta,unit_cost,extended_cost,created_by)
 VALUES(t,c,w,lot_item,doc,lot_line,'RECEIPT',20,10,200,actor) RETURNING id INTO lot_movement;
 INSERT INTO inventory_stock_movements(tenant_id,company_id,warehouse_id,item_id,document_id,document_line_id,movement_type,quantity_delta,unit_cost,extended_cost,created_by)
 VALUES(t,c,w,serial_item,doc,serial_line,'RECEIPT',1,100,100,actor) RETURNING id INTO serial_movement;

 INSERT INTO inventory_lots(tenant_id,company_id,item_id,lot_code,manufactured_on,expires_on,created_by)
 VALUES(t,c,lot_item,'LOT-2026-001',current_date-2,current_date+365,actor) RETURNING id INTO lot_id;
 INSERT INTO inventory_serials(tenant_id,company_id,item_id,serial_number,created_by)
 VALUES(t,c,serial_item,'SN-000001',actor) RETURNING id INTO serial_id;

 INSERT INTO inventory_movement_tracking(tenant_id,company_id,movement_id,item_id,lot_id,quantity)
 VALUES(t,c,lot_movement,lot_item,lot_id,20);
 blocked:=false;
 BEGIN
  INSERT INTO inventory_movement_tracking(tenant_id,company_id,movement_id,item_id,lot_id,quantity)
  VALUES(t,c,lot_movement,lot_item,lot_id,1);
 EXCEPTION WHEN raise_exception THEN blocked:=true;
 END;
 IF NOT blocked THEN RAISE EXCEPTION 'Lot traceability quantity exceeded the stock movement quantity'; END IF;
 INSERT INTO inventory_movement_tracking(tenant_id,company_id,movement_id,item_id,serial_id,quantity)
 VALUES(t,c,serial_movement,serial_item,serial_id,1);
 INSERT INTO inventory_movement_tracking_completions(tenant_id,company_id,movement_id,item_id,completed_by)
 VALUES(t,c,lot_movement,lot_item,actor);
 IF NOT EXISTS(SELECT 1 FROM inventory_movement_tracking_completions WHERE tenant_id=t AND company_id=c AND movement_id=lot_movement) THEN
  RAISE EXCEPTION 'Exact lot coverage could not be finalized';
 END IF;
 blocked:=false;
 BEGIN
  UPDATE inventory_items SET tracking_mode='NONE' WHERE tenant_id=t AND company_id=c AND id=lot_item;
 EXCEPTION WHEN raise_exception THEN blocked:=true;
 END;
 IF NOT blocked THEN RAISE EXCEPTION 'Tracking policy changed after stock movement history existed'; END IF;

 blocked:=false;
 BEGIN
  INSERT INTO inventory_movement_tracking(tenant_id,company_id,movement_id,item_id,serial_id,quantity)
  VALUES(t,c,serial_movement,serial_item,serial_id,1);
 EXCEPTION WHEN unique_violation OR raise_exception THEN blocked:=true;
 END;
 IF NOT blocked THEN RAISE EXCEPTION 'A serial number was assigned to more than one movement'; END IF;

 blocked:=false;
 BEGIN
  INSERT INTO inventory_movement_tracking(tenant_id,company_id,movement_id,item_id,lot_id,quantity)
  VALUES(t,c,serial_movement,serial_item,lot_id,1);
 EXCEPTION WHEN foreign_key_violation OR check_violation OR raise_exception THEN blocked:=true;
 END;
 IF NOT blocked THEN RAISE EXCEPTION 'Lot tracking accepted a mismatched item'; END IF;

 blocked:=false;
 BEGIN
  UPDATE inventory_movement_tracking SET quantity=19
   WHERE tenant_id=t AND company_id=c AND movement_id=serial_movement;
 EXCEPTION WHEN raise_exception THEN blocked:=true;
 END;
 IF NOT blocked THEN RAISE EXCEPTION 'Movement tracking was mutable'; END IF;

 blocked:=false;
 BEGIN
  INSERT INTO inventory_movement_tracking(tenant_id,company_id,movement_id,item_id,serial_id,quantity)
  VALUES(t,c,lot_movement,lot_item,serial_id,1);
 EXCEPTION WHEN foreign_key_violation OR raise_exception THEN blocked:=true;
 END;
 IF NOT blocked THEN RAISE EXCEPTION 'Cross-item serial reference was accepted'; END IF;
END $$;

DO $$
BEGIN
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_inventory_item_tracking_policy' AND NOT tgisinternal) THEN
  RAISE EXCEPTION 'Tracking policy must be frozen after movement history exists';
 END IF;
 IF position('Tracked quantity exceeds the inventory movement quantity' in pg_get_functiondef('guard_inventory_movement_tracking()'::regprocedure))=0 THEN
  RAISE EXCEPTION 'Traceability quantities must not exceed the stock movement quantity';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_inventory_lot_append_only' AND NOT tgisinternal) OR
    NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_inventory_serial_append_only' AND NOT tgisinternal) THEN
  RAISE EXCEPTION 'Lot and serial master records must be append-only';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_inventory_tracking_completion_guard' AND NOT tgisinternal) THEN
  RAISE EXCEPTION 'Traceability completion must be guarded by the database';
 END IF;
 IF EXISTS(SELECT 1 FROM pg_class WHERE relname='inventory_movement_tracking_completions' AND (NOT relrowsecurity OR NOT relforcerowsecurity)) THEN
  RAISE EXCEPTION 'Traceability completion records must force tenant RLS';
 END IF;
 IF position('Traceability must cover the exact inventory movement quantity' in pg_get_functiondef('guard_inventory_movement_tracking_completion()'::regprocedure))=0 THEN
  RAISE EXCEPTION 'Movement traceability completion must require exact quantity coverage';
 END IF;
 IF has_table_privilege('samaneh_runtime','inventory_lots','UPDATE') OR has_table_privilege('samaneh_runtime','inventory_serials','DELETE') THEN
  RAISE EXCEPTION 'Runtime role must not mutate lot or serial master identities';
 END IF;
END $$;
ROLLBACK;

-- Inventory lot and serial traceability with tenant/company-safe movement references.
BEGIN;

ALTER TABLE inventory_items
 ADD COLUMN tracking_mode varchar(8) NOT NULL DEFAULT 'NONE',
 ADD CONSTRAINT ck_inventory_item_tracking_mode CHECK(tracking_mode IN ('NONE','LOT','SERIAL'));

ALTER TABLE inventory_stock_movements
 ADD CONSTRAINT uq_inventory_movement_tracking_target UNIQUE(tenant_id,company_id,id,item_id);

CREATE TABLE inventory_lots(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL, item_id uuid NOT NULL,
 lot_code varchar(80) NOT NULL,
 manufactured_on date NULL, expires_on date NULL,
 supplier_lot_code varchar(80) NOT NULL DEFAULT '',
 created_by uuid NOT NULL, created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_inventory_lot_item FOREIGN KEY(tenant_id,company_id,item_id)
  REFERENCES inventory_items(tenant_id,company_id,id),
 CONSTRAINT uq_inventory_lot_id_item UNIQUE(tenant_id,company_id,id,item_id),
 CONSTRAINT uq_inventory_lot_code UNIQUE(tenant_id,company_id,item_id,lot_code),
 CONSTRAINT ck_inventory_lot_code CHECK(length(btrim(lot_code)) BETWEEN 1 AND 80),
 CONSTRAINT ck_inventory_lot_dates CHECK(expires_on IS NULL OR manufactured_on IS NULL OR expires_on>=manufactured_on)
);

CREATE TABLE inventory_serials(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL, item_id uuid NOT NULL,
 serial_number varchar(120) NOT NULL,
 manufacturer_serial varchar(120) NOT NULL DEFAULT '',
 created_by uuid NOT NULL, created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_inventory_serial_item FOREIGN KEY(tenant_id,company_id,item_id)
  REFERENCES inventory_items(tenant_id,company_id,id),
 CONSTRAINT uq_inventory_serial_id_item UNIQUE(tenant_id,company_id,id,item_id),
 CONSTRAINT uq_inventory_serial_number UNIQUE(tenant_id,company_id,item_id,serial_number),
 CONSTRAINT ck_inventory_serial_number CHECK(length(btrim(serial_number)) BETWEEN 1 AND 120)
);

CREATE TABLE inventory_movement_tracking(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL,
 movement_id uuid NOT NULL, item_id uuid NOT NULL,
 lot_id uuid NULL, serial_id uuid NULL,
 quantity numeric(28,8) NOT NULL,
 created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_inventory_tracking_movement FOREIGN KEY(tenant_id,company_id,movement_id,item_id)
  REFERENCES inventory_stock_movements(tenant_id,company_id,id,item_id),
 CONSTRAINT fk_inventory_tracking_lot FOREIGN KEY(tenant_id,company_id,lot_id,item_id)
  REFERENCES inventory_lots(tenant_id,company_id,id,item_id),
 CONSTRAINT fk_inventory_tracking_serial FOREIGN KEY(tenant_id,company_id,serial_id,item_id)
  REFERENCES inventory_serials(tenant_id,company_id,id,item_id),
 CONSTRAINT ck_inventory_tracking_reference CHECK(
  (lot_id IS NOT NULL AND serial_id IS NULL AND quantity>0) OR
  (lot_id IS NULL AND serial_id IS NOT NULL AND quantity=1)
 )
);
CREATE UNIQUE INDEX uq_inventory_tracking_serial_per_movement
 ON inventory_movement_tracking(tenant_id,company_id,movement_id,serial_id) WHERE serial_id IS NOT NULL;
CREATE INDEX ix_inventory_tracking_lot ON inventory_movement_tracking(tenant_id,company_id,lot_id)
 WHERE lot_id IS NOT NULL;

CREATE OR REPLACE FUNCTION guard_inventory_movement_tracking()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE mode varchar(8);
BEGIN
 IF TG_OP<>'INSERT' THEN RAISE EXCEPTION 'Inventory movement tracking is append-only'; END IF;
 SELECT tracking_mode INTO mode FROM inventory_items
  WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id AND id=NEW.item_id;
 IF mode IS NULL THEN RAISE EXCEPTION 'Tracked inventory item not found'; END IF;
 IF mode='LOT' AND (NEW.lot_id IS NULL OR NEW.serial_id IS NOT NULL) THEN
  RAISE EXCEPTION 'LOT-tracked movement requires exactly one lot reference';
 END IF;
 IF mode='SERIAL' AND (NEW.serial_id IS NULL OR NEW.lot_id IS NOT NULL OR NEW.quantity<>1) THEN
  RAISE EXCEPTION 'SERIAL-tracked movement requires one unique serial unit';
 END IF;
 IF mode='NONE' THEN RAISE EXCEPTION 'Untracked inventory item cannot receive lot/serial references'; END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_inventory_movement_tracking_guard
 BEFORE INSERT OR UPDATE OR DELETE ON inventory_movement_tracking
 FOR EACH ROW EXECUTE FUNCTION guard_inventory_movement_tracking();

DO $$
DECLARE t text;
BEGIN
 FOREACH t IN ARRAY ARRAY['inventory_lots','inventory_serials','inventory_movement_tracking'] LOOP
  EXECUTE format('ALTER TABLE %I ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('CREATE POLICY %I ON %I USING(tenant_id=nullif(current_setting(''app.tenant_id'',true),'''')::uuid) WITH CHECK(tenant_id=nullif(current_setting(''app.tenant_id'',true),'''')::uuid)','tenant_isolation_'||t,t);
 END LOOP;
END $$;

ALTER TABLE inventory_lots FORCE ROW LEVEL SECURITY;
ALTER TABLE inventory_serials FORCE ROW LEVEL SECURITY;
ALTER TABLE inventory_movement_tracking FORCE ROW LEVEL SECURITY;
GRANT SELECT,INSERT,UPDATE,DELETE ON TABLE inventory_lots,inventory_serials TO samaneh_runtime;
GRANT SELECT,INSERT ON TABLE inventory_movement_tracking TO samaneh_runtime;

COMMIT;

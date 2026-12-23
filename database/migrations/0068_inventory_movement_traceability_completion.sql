-- Finalize complete lot/serial coverage for each tracked stock movement.
BEGIN;
CREATE TABLE inventory_movement_tracking_completions(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL,
 movement_id uuid NOT NULL, item_id uuid NOT NULL,
 completed_by uuid NOT NULL, completed_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_inventory_tracking_completion_movement
  FOREIGN KEY(tenant_id,company_id,movement_id,item_id)
  REFERENCES inventory_stock_movements(tenant_id,company_id,id,item_id),
 CONSTRAINT uq_inventory_tracking_completion_movement UNIQUE(tenant_id,company_id,movement_id),
 CONSTRAINT uq_inventory_tracking_completion_id UNIQUE(tenant_id,company_id,id)
);
CREATE INDEX ix_inventory_tracking_completion_item
 ON inventory_movement_tracking_completions(tenant_id,company_id,item_id,completed_at);
ALTER TABLE inventory_movement_tracking_completions ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_inventory_movement_tracking_completions
 ON inventory_movement_tracking_completions
 USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid)
 WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
ALTER TABLE inventory_movement_tracking_completions FORCE ROW LEVEL SECURITY;
GRANT SELECT,INSERT ON TABLE inventory_movement_tracking_completions TO samaneh_runtime;

CREATE OR REPLACE FUNCTION guard_inventory_movement_tracking()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE mode varchar(8); movement_quantity numeric(28,8); already_tracked numeric(28,8);
BEGIN
 IF TG_OP<>'INSERT' THEN RAISE EXCEPTION 'Inventory movement tracking is append-only'; END IF;
 IF EXISTS(SELECT 1 FROM inventory_movement_tracking_completions x WHERE x.tenant_id=NEW.tenant_id AND x.company_id=NEW.company_id AND x.movement_id=NEW.movement_id) THEN
  RAISE EXCEPTION 'Inventory movement traceability is already finalized';
 END IF;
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
 SELECT abs(quantity_delta) INTO movement_quantity FROM inventory_stock_movements
  WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id AND id=NEW.movement_id AND item_id=NEW.item_id
  FOR UPDATE;
 IF movement_quantity IS NULL THEN RAISE EXCEPTION 'Inventory movement not found for traceability'; END IF;
 SELECT coalesce(sum(quantity),0) INTO already_tracked FROM inventory_movement_tracking
  WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id AND movement_id=NEW.movement_id;
 IF already_tracked+NEW.quantity>movement_quantity THEN
  RAISE EXCEPTION 'Tracked quantity exceeds the inventory movement quantity';
 END IF;
 RETURN NEW;
END $$;

CREATE OR REPLACE FUNCTION guard_inventory_movement_tracking_completion()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE movement_quantity numeric(28,8); tracked_quantity numeric(28,8); mode varchar(8);
BEGIN
 IF TG_OP<>'INSERT' THEN RAISE EXCEPTION 'Inventory movement traceability completion is append-only'; END IF;
 SELECT abs(m.quantity_delta),i.tracking_mode INTO movement_quantity,mode
  FROM inventory_stock_movements m JOIN inventory_items i
   ON i.tenant_id=m.tenant_id AND i.company_id=m.company_id AND i.id=m.item_id
  WHERE m.tenant_id=NEW.tenant_id AND m.company_id=NEW.company_id AND m.id=NEW.movement_id AND m.item_id=NEW.item_id
  FOR UPDATE OF m;
 IF movement_quantity IS NULL OR mode NOT IN('LOT','SERIAL') THEN RAISE EXCEPTION 'A tracked inventory movement is required'; END IF;
 SELECT coalesce(sum(quantity),0) INTO tracked_quantity FROM inventory_movement_tracking
  WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id AND movement_id=NEW.movement_id AND item_id=NEW.item_id;
 IF tracked_quantity<>movement_quantity THEN RAISE EXCEPTION 'Traceability must cover the exact inventory movement quantity'; END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_inventory_tracking_completion_guard
 BEFORE INSERT OR UPDATE OR DELETE ON inventory_movement_tracking_completions
 FOR EACH ROW EXECUTE FUNCTION guard_inventory_movement_tracking_completion();
COMMIT;

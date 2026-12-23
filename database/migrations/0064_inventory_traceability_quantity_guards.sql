-- Enforce quantitative completeness bounds for inventory traceability and freeze tracking policy after movement.
BEGIN;

CREATE OR REPLACE FUNCTION guard_inventory_movement_tracking()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE mode varchar(8); movement_quantity numeric(28,8); already_tracked numeric(28,8);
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

CREATE OR REPLACE FUNCTION guard_inventory_item_tracking_policy()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF NEW.tracking_mode IS DISTINCT FROM OLD.tracking_mode AND
   (EXISTS(SELECT 1 FROM inventory_stock_movements m WHERE m.tenant_id=OLD.tenant_id AND m.company_id=OLD.company_id AND m.item_id=OLD.id)
    OR EXISTS(SELECT 1 FROM inventory_lots l WHERE l.tenant_id=OLD.tenant_id AND l.company_id=OLD.company_id AND l.item_id=OLD.id)
    OR EXISTS(SELECT 1 FROM inventory_serials s WHERE s.tenant_id=OLD.tenant_id AND s.company_id=OLD.company_id AND s.item_id=OLD.id))
 THEN RAISE EXCEPTION 'Inventory tracking policy cannot change after traceable stock history exists'; END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_inventory_item_tracking_policy
 BEFORE UPDATE OF tracking_mode ON inventory_items
 FOR EACH ROW EXECUTE FUNCTION guard_inventory_item_tracking_policy();

COMMIT;

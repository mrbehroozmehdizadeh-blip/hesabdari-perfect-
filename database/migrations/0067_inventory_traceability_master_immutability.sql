-- Make inventory lot and serial master identities append-only for runtime sessions.
BEGIN;
CREATE OR REPLACE FUNCTION guard_inventory_lot_serial_append_only()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP<>'INSERT' THEN RAISE EXCEPTION 'Inventory lot and serial identities are append-only'; END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_inventory_lot_append_only
 BEFORE UPDATE OR DELETE ON inventory_lots
 FOR EACH ROW EXECUTE FUNCTION guard_inventory_lot_serial_append_only();
CREATE TRIGGER trg_inventory_serial_append_only
 BEFORE UPDATE OR DELETE ON inventory_serials
 FOR EACH ROW EXECUTE FUNCTION guard_inventory_lot_serial_append_only();
REVOKE UPDATE,DELETE ON TABLE inventory_lots,inventory_serials FROM samaneh_runtime;
GRANT SELECT,INSERT ON TABLE inventory_lots,inventory_serials TO samaneh_runtime;
COMMIT;

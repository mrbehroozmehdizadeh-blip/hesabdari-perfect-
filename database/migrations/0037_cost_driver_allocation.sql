-- Driver-based overhead allocation (fixed weight, quantity, hours and amount).
BEGIN;
ALTER TABLE cost_allocation_rules ADD COLUMN allocation_basis varchar(12) NOT NULL DEFAULT 'WEIGHT';
ALTER TABLE cost_allocation_rules ADD COLUMN driver_cost_element_id uuid;
ALTER TABLE cost_allocation_rules ALTER COLUMN allocation_weight DROP NOT NULL;
ALTER TABLE cost_allocation_rules DROP CONSTRAINT ck_cost_rule_weight;
ALTER TABLE cost_allocation_rules ADD CONSTRAINT fk_cost_rule_driver_element
 FOREIGN KEY(tenant_id,company_id,driver_cost_element_id) REFERENCES cost_elements(tenant_id,company_id,id);
ALTER TABLE cost_allocation_rules ADD CONSTRAINT ck_cost_rule_basis CHECK(
 (allocation_basis='WEIGHT' AND allocation_weight IS NOT NULL AND allocation_weight>0 AND allocation_weight<=1 AND driver_cost_element_id IS NULL) OR
 (allocation_basis IN('QUANTITY','HOURS','AMOUNT') AND allocation_weight IS NULL AND driver_cost_element_id IS NOT NULL)
);
ALTER TABLE cost_allocation_batch_lines ADD COLUMN allocation_basis varchar(12) NOT NULL DEFAULT 'WEIGHT';
ALTER TABLE cost_allocation_batch_lines ADD COLUMN driver_value numeric(28,8) NOT NULL DEFAULT 0;
ALTER TABLE cost_allocation_batch_lines ADD CONSTRAINT ck_cost_batch_line_driver CHECK(
 (allocation_basis='WEIGHT' AND driver_value=0) OR
 (allocation_basis IN('QUANTITY','HOURS','AMOUNT') AND driver_value>0)
);
COMMIT;

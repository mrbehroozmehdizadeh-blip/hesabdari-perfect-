BEGIN;

-- Supports historical inventory movement reports filtered by company and posting date.
CREATE INDEX IF NOT EXISTS ix_inventory_documents_reporting_date
    ON inventory_documents(tenant_id,company_id,document_status,document_date,id);

-- Covers the join and grouping keys used by the allowlisted inventory analytics source.
CREATE INDEX IF NOT EXISTS ix_inventory_movements_reporting_document
    ON inventory_stock_movements(tenant_id,company_id,document_id,warehouse_id,item_id)
    INCLUDE(quantity_delta,extended_cost);

COMMIT;

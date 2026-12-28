-- Parse and plan the exact allowlisted source-query shapes used by the API.
BEGIN;
PREPARE analytics_inventory(uuid,uuid,date) AS
 SELECT i.item_code,i.item_name,w.warehouse_code,w.warehouse_name,
        COALESCE(sum(m.quantity_delta),0),
        COALESCE(sum(CASE WHEN m.quantity_delta>0 THEN m.extended_cost ELSE -m.extended_cost END),0)
   FROM inventory_stock_movements m
   JOIN inventory_documents d ON d.tenant_id=m.tenant_id AND d.company_id=m.company_id AND d.id=m.document_id
   JOIN inventory_items i ON i.tenant_id=m.tenant_id AND i.company_id=m.company_id AND i.id=m.item_id
   JOIN inventory_warehouses w ON w.tenant_id=m.tenant_id AND w.company_id=m.company_id AND w.id=m.warehouse_id
  WHERE m.tenant_id=$1 AND m.company_id=$2 AND d.document_status='POSTED' AND d.document_date<=$3
  GROUP BY i.item_code,i.item_name,w.warehouse_code,w.warehouse_name
  ORDER BY i.item_code,i.item_name,w.warehouse_code,w.warehouse_name LIMIT 1001;
EXPLAIN EXECUTE analytics_inventory('00000000-0000-0000-0000-000000000001','00000000-0000-0000-0000-000000000002',DATE '2026-12-31');
DEALLOCATE analytics_inventory;

PREPARE analytics_payroll(uuid,uuid,date) AS
 SELECT p.period_code,p.period_start,p.period_end,pr.currency_code,
        COALESCE(sum(pr.gross_earnings),0),COALESCE(sum(pr.employee_deductions),0),
        COALESCE(sum(pr.income_tax),0),COALESCE(sum(pr.employer_contributions),0),
        COALESCE(sum(pr.net_pay),0),COALESCE(sum(pr.employee_count),0)
   FROM payroll_runs pr
   JOIN payroll_periods p ON p.tenant_id=pr.tenant_id AND p.company_id=pr.company_id AND p.id=pr.payroll_period_id
  WHERE pr.tenant_id=$1 AND pr.company_id=$2 AND pr.run_status IN ('APPROVED','POSTED') AND p.period_end<=$3
  GROUP BY p.period_code,p.period_start,p.period_end,pr.currency_code
  ORDER BY p.period_code,p.period_start,p.period_end,pr.currency_code LIMIT 1001;
EXPLAIN EXECUTE analytics_payroll('00000000-0000-0000-0000-000000000001','00000000-0000-0000-0000-000000000002',DATE '2026-12-31');
DEALLOCATE analytics_payroll;

PREPARE analytics_invoice_aging(uuid,uuid,date,text) AS
 WITH invoice_balances AS (
  SELECT d.id,d.invoice_type,d.currency_code,d.due_date,d.grand_total,
         COALESCE(sum(s.amount) FILTER(WHERE s.settlement_date<=$3),0) AS settled_amount
    FROM invoice_documents d
    LEFT JOIN invoice_settlements s ON s.tenant_id=d.tenant_id AND s.company_id=d.company_id
      AND s.invoice_id=d.id AND s.settlement_date<=$3
   WHERE d.tenant_id=$1 AND d.company_id=$2 AND d.invoice_date<=$3 AND d.currency_code=$4
   GROUP BY d.id
 )
 SELECT invoice_type,currency_code,
        CASE WHEN due_date>=$3 THEN 'NOT_DUE' WHEN $3-due_date<=30 THEN 'DUE_1_30'
             WHEN $3-due_date<=60 THEN 'DUE_31_60' WHEN $3-due_date<=90 THEN 'DUE_61_90' ELSE 'DUE_OVER_90' END,
        COALESCE(count(*),0),COALESCE(sum(grand_total),0),COALESCE(sum(settled_amount),0),
        COALESCE(sum(grand_total-settled_amount),0),
        COALESCE(sum(CASE WHEN due_date<$3 THEN grand_total-settled_amount ELSE 0 END),0)
   FROM invoice_balances
  GROUP BY invoice_type,currency_code,3 ORDER BY invoice_type,currency_code,3 LIMIT 1001;
EXPLAIN EXECUTE analytics_invoice_aging('00000000-0000-0000-0000-000000000001','00000000-0000-0000-0000-000000000002',DATE '2026-12-31','IRR');
DEALLOCATE analytics_invoice_aging;
ROLLBACK;

-- Validate the exact allowlisted treasury maturity/allocation source query.
BEGIN;
PREPARE analytics_treasury(uuid,uuid,date) AS
 WITH active_allocations AS (
  SELECT a.tenant_id,a.company_id,a.instrument_id,
         COALESCE(sum(a.amount) FILTER(WHERE r.id IS NULL),0) AS allocated_amount
    FROM treasury_instrument_invoice_allocations a
    LEFT JOIN treasury_instrument_invoice_allocation_reversals r
      ON r.tenant_id=a.tenant_id AND r.company_id=a.company_id AND r.allocation_id=a.id
   WHERE a.tenant_id=$1 AND a.company_id=$2
   GROUP BY a.tenant_id,a.company_id,a.instrument_id
 )
 SELECT i.instrument_type,i.currency_code,
        CASE WHEN i.due_date<$3 THEN 'OVERDUE'
             WHEN i.due_date=$3 THEN 'DUE_TODAY'
             WHEN i.due_date<=$3+30 THEN 'DUE_1_30'
             WHEN i.due_date<=$3+60 THEN 'DUE_31_60'
             WHEN i.due_date<=$3+90 THEN 'DUE_61_90'
             ELSE 'DUE_OVER_90' END,
        i.instrument_status,count(*)::bigint,COALESCE(sum(i.amount),0),
        COALESCE(sum(COALESCE(a.allocated_amount,0)),0),
        COALESCE(sum(i.amount-COALESCE(a.allocated_amount,0)),0)
   FROM treasury_instruments i
   LEFT JOIN active_allocations a
     ON a.tenant_id=i.tenant_id AND a.company_id=i.company_id AND a.instrument_id=i.id
  WHERE i.tenant_id=$1 AND i.company_id=$2 AND i.issue_date<=$3
    AND i.instrument_status IN ('RECEIVED','DEPOSITED','ISSUED')
  GROUP BY i.instrument_type,i.currency_code,3,i.instrument_status
  ORDER BY i.currency_code,i.instrument_type,3,i.instrument_status LIMIT 1001;
EXPLAIN EXECUTE analytics_treasury('00000000-0000-0000-0000-000000000001','00000000-0000-0000-0000-000000000002',DATE '2026-12-31');
DEALLOCATE analytics_treasury;
ROLLBACK;

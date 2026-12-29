-- Validate deterministic latest bank statement position source.
BEGIN;
PREPARE analytics_bank_positions(uuid,uuid,date) AS
 WITH latest_statement AS (
  SELECT DISTINCT ON (s.tenant_id,s.company_id,s.bank_account_id)
         s.tenant_id,s.company_id,s.bank_account_id,s.statement_date,
         s.opening_balance,s.closing_balance
    FROM bank_statements s
   WHERE s.tenant_id=$1 AND s.company_id=$2 AND s.statement_date<=$3
   ORDER BY s.tenant_id,s.company_id,s.bank_account_id,s.statement_date DESC,s.imported_at DESC,s.id DESC
 )
 SELECT b.bank_name,b.account_title,b.currency_code,s.statement_date,
        count(*)::bigint,COALESCE(sum(s.opening_balance),0),COALESCE(sum(s.closing_balance),0)
   FROM latest_statement s
   JOIN bank_accounts b ON b.tenant_id=s.tenant_id AND b.company_id=s.company_id AND b.id=s.bank_account_id
  WHERE b.tenant_id=$1 AND b.company_id=$2 AND b.is_active
  GROUP BY b.bank_name,b.account_title,b.currency_code,s.statement_date
  ORDER BY b.currency_code,b.bank_name,b.account_title,s.statement_date DESC LIMIT 1001;
EXPLAIN EXECUTE analytics_bank_positions('00000000-0000-0000-0000-000000000001','00000000-0000-0000-0000-000000000002',DATE '2026-12-31');
DEALLOCATE analytics_bank_positions;
ROLLBACK;

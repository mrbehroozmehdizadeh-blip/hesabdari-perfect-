-- Bind every payroll payment line to the exact employee bank-account version
-- selected when the payment batch is created. Historical accounts remain immutable.
BEGIN;
ALTER TABLE payroll_payment_batch_lines
 ADD COLUMN employee_payment_account_id uuid;
ALTER TABLE payroll_payment_batch_lines
 ADD CONSTRAINT fk_payroll_payment_line_employee_account
 FOREIGN KEY(tenant_id,company_id,employee_payment_account_id)
 REFERENCES employee_payment_accounts(tenant_id,company_id,id);
CREATE INDEX ix_payroll_payment_line_employee_account
 ON payroll_payment_batch_lines(tenant_id,company_id,employee_payment_account_id);

CREATE OR REPLACE FUNCTION guard_payroll_payment_line_lifecycle()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE batch_state varchar(20);
BEGIN
 IF TG_OP='DELETE' THEN RAISE EXCEPTION 'Payroll payment lines cannot be deleted'; END IF;
 IF TG_OP='INSERT' THEN
  SELECT batch_status INTO batch_state FROM payroll_payment_batches
   WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id AND id=NEW.batch_id;
  IF batch_state IS DISTINCT FROM 'DRAFT' OR NEW.line_status<>'PENDING'
     OR NEW.bank_statement_line_id IS NOT NULL OR NEW.settled_by IS NOT NULL OR NEW.settled_at IS NOT NULL
     OR NEW.employee_payment_account_id IS NULL
     OR NOT EXISTS(
       SELECT 1 FROM employee_payment_accounts p
        WHERE p.tenant_id=NEW.tenant_id AND p.company_id=NEW.company_id
          AND p.id=NEW.employee_payment_account_id AND p.employee_id=NEW.employee_id
          AND p.is_active AND p.is_primary AND p.currency_code=NEW.currency_code
     )
  THEN RAISE EXCEPTION 'Payment lines require a current primary employee payment account when created in a draft batch'; END IF;
  RETURN NEW;
 END IF;
 SELECT batch_status INTO batch_state FROM payroll_payment_batches
  WHERE tenant_id=OLD.tenant_id AND company_id=OLD.company_id AND id=OLD.batch_id;
 IF OLD.line_status='PENDING' AND NEW.line_status='SETTLED' AND batch_state IN('APPROVED','PARTIALLY_SETTLED')
    AND (NEW.tenant_id,NEW.company_id,NEW.id,NEW.batch_id,NEW.payroll_result_id,NEW.employee_id,
         NEW.employee_number,NEW.employee_name,NEW.currency_code,NEW.payment_amount,
         NEW.employee_payment_account_id,NEW.created_at)
      IS NOT DISTINCT FROM
        (OLD.tenant_id,OLD.company_id,OLD.id,OLD.batch_id,OLD.payroll_result_id,OLD.employee_id,
         OLD.employee_number,OLD.employee_name,OLD.currency_code,OLD.payment_amount,
         OLD.employee_payment_account_id,OLD.created_at)
    AND NEW.bank_statement_line_id IS NOT NULL AND NEW.settled_by IS NOT NULL AND NEW.settled_at IS NOT NULL
 THEN
  IF NOT EXISTS(
   SELECT 1 FROM bank_statement_lines l
   JOIN bank_statements s ON s.tenant_id=l.tenant_id AND s.company_id=l.company_id AND s.id=l.statement_id
   JOIN payroll_payment_batches b ON b.tenant_id=l.tenant_id AND b.company_id=l.company_id AND b.id=NEW.batch_id
   WHERE l.tenant_id=NEW.tenant_id AND l.company_id=NEW.company_id AND l.id=NEW.bank_statement_line_id
     AND l.amount=-NEW.payment_amount AND s.bank_account_id=b.bank_account_id
     AND NOT EXISTS(SELECT 1 FROM bank_reconciliation_matches m
       WHERE m.tenant_id=l.tenant_id AND m.company_id=l.company_id AND m.bank_statement_line_id=l.id)
  ) THEN RAISE EXCEPTION 'Settlement must match an unused outgoing bank statement line for the batch bank account'; END IF;
  RETURN NEW;
 END IF;
 RAISE EXCEPTION 'Payroll payment line snapshot is immutable';
END $$;
COMMIT;

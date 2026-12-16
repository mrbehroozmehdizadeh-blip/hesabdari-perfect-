BEGIN;

INSERT INTO authorization_permissions(permission_code,description) VALUES
 ('PAYROLL_PAYMENT_READ','مشاهده دسته‌های پرداخت حقوق و وضعیت تسویه'),
 ('PAYROLL_PAYMENT_MANAGE','ایجاد، تأیید و ثبت مستندات تسویه پرداخت حقوق')
ON CONFLICT(permission_code) DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code)
 SELECT 'FINANCE_ADMIN',permission_code FROM authorization_permissions
 WHERE permission_code IN('PAYROLL_PAYMENT_READ','PAYROLL_PAYMENT_MANAGE')
ON CONFLICT DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code) VALUES
 ('FINANCE_ACCOUNTANT','PAYROLL_PAYMENT_READ'),
 ('FINANCE_ACCOUNTANT','PAYROLL_PAYMENT_MANAGE')
ON CONFLICT DO NOTHING;

CREATE TABLE payroll_payment_batches(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL,
 company_id uuid NOT NULL,
 payroll_run_id uuid NOT NULL,
 bank_account_id uuid NOT NULL,
 batch_number varchar(60) NOT NULL,
 currency_code char(3) NOT NULL,
 total_amount numeric(28,8) NOT NULL,
 line_count integer NOT NULL,
 batch_status varchar(20) NOT NULL DEFAULT 'DRAFT',
 created_by uuid NOT NULL,
 created_at timestamptz NOT NULL DEFAULT now(),
 approved_by uuid,
 approved_at timestamptz,
 CONSTRAINT fk_payroll_payment_run FOREIGN KEY(tenant_id,company_id,payroll_run_id)
  REFERENCES payroll_runs(tenant_id,company_id,id),
 CONSTRAINT fk_payroll_payment_bank FOREIGN KEY(tenant_id,company_id,bank_account_id)
  REFERENCES bank_accounts(tenant_id,company_id,id),
 CONSTRAINT fk_payroll_payment_approver FOREIGN KEY(tenant_id,company_id,approved_by)
  REFERENCES company_memberships(tenant_id,company_id,user_id),
 CONSTRAINT uq_payroll_payment_batch_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_payroll_payment_run UNIQUE(tenant_id,company_id,payroll_run_id),
 CONSTRAINT uq_payroll_payment_batch_number UNIQUE(tenant_id,company_id,batch_number),
 CONSTRAINT ck_payroll_payment_batch_currency CHECK(currency_code ~ '^[A-Z]{3}$'),
 CONSTRAINT ck_payroll_payment_batch_totals CHECK(total_amount>0 AND line_count>0),
 CONSTRAINT ck_payroll_payment_batch_status CHECK(
  (batch_status='DRAFT' AND approved_by IS NULL AND approved_at IS NULL) OR
  (batch_status IN('APPROVED','PARTIALLY_SETTLED','SETTLED') AND approved_by IS NOT NULL AND approved_at IS NOT NULL)
 )
);

CREATE TABLE payroll_payment_batch_lines(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL,
 company_id uuid NOT NULL,
 batch_id uuid NOT NULL,
 payroll_result_id uuid NOT NULL,
 employee_id uuid NOT NULL,
 employee_number varchar(40) NOT NULL,
 employee_name varchar(201) NOT NULL,
 currency_code char(3) NOT NULL,
 payment_amount numeric(28,8) NOT NULL,
 line_status varchar(12) NOT NULL DEFAULT 'PENDING',
 bank_statement_line_id uuid,
 settled_by uuid,
 settled_at timestamptz,
 created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_payroll_payment_line_batch FOREIGN KEY(tenant_id,company_id,batch_id)
  REFERENCES payroll_payment_batches(tenant_id,company_id,id),
 CONSTRAINT fk_payroll_payment_line_result FOREIGN KEY(tenant_id,company_id,payroll_result_id)
  REFERENCES payroll_run_employee_results(tenant_id,company_id,id),
 CONSTRAINT fk_payroll_payment_line_employee FOREIGN KEY(tenant_id,company_id,employee_id)
  REFERENCES employees(tenant_id,company_id,id),
 CONSTRAINT fk_payroll_payment_line_statement FOREIGN KEY(tenant_id,company_id,bank_statement_line_id)
  REFERENCES bank_statement_lines(tenant_id,company_id,id),
 CONSTRAINT fk_payroll_payment_line_settler FOREIGN KEY(tenant_id,company_id,settled_by)
  REFERENCES company_memberships(tenant_id,company_id,user_id),
 CONSTRAINT uq_payroll_payment_line_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_payroll_payment_result UNIQUE(tenant_id,company_id,payroll_result_id),
 CONSTRAINT uq_payroll_payment_statement_line UNIQUE(tenant_id,company_id,bank_statement_line_id),
 CONSTRAINT ck_payroll_payment_line_amount CHECK(payment_amount>0),
 CONSTRAINT ck_payroll_payment_line_status CHECK(
  (line_status='PENDING' AND bank_statement_line_id IS NULL AND settled_by IS NULL AND settled_at IS NULL) OR
  (line_status='SETTLED' AND bank_statement_line_id IS NOT NULL AND settled_by IS NOT NULL AND settled_at IS NOT NULL)
 )
);

CREATE INDEX ix_payroll_payment_batches_status
 ON payroll_payment_batches(tenant_id,company_id,batch_status,created_at DESC);
CREATE INDEX ix_payroll_payment_lines_batch
 ON payroll_payment_batch_lines(tenant_id,company_id,batch_id,line_status);

ALTER TABLE payroll_payment_batches ENABLE ROW LEVEL SECURITY;
ALTER TABLE payroll_payment_batch_lines ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_payroll_payment_batches ON payroll_payment_batches
 USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid)
 WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
CREATE POLICY tenant_payroll_payment_lines ON payroll_payment_batch_lines
 USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid)
 WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);

CREATE OR REPLACE FUNCTION guard_payroll_payment_batch_lifecycle()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP='DELETE' THEN RAISE EXCEPTION 'Payroll payment batches cannot be deleted'; END IF;
 IF OLD.batch_status='DRAFT' AND NEW.batch_status='DRAFT' THEN
  IF (NEW.tenant_id,NEW.company_id,NEW.id,NEW.payroll_run_id,NEW.bank_account_id,NEW.batch_number,
      NEW.currency_code,NEW.total_amount,NEW.line_count,NEW.created_by,NEW.created_at)
     IS DISTINCT FROM
     (OLD.tenant_id,OLD.company_id,OLD.id,OLD.payroll_run_id,OLD.bank_account_id,OLD.batch_number,
      OLD.currency_code,OLD.total_amount,OLD.line_count,OLD.created_by,OLD.created_at)
  THEN RAISE EXCEPTION 'Payroll payment batch snapshot is immutable'; END IF;
  RETURN NEW;
 END IF;
 IF OLD.batch_status='DRAFT' AND NEW.batch_status='APPROVED'
    AND NEW.approved_by IS NOT NULL AND NEW.approved_by<>OLD.created_by AND NEW.approved_at IS NOT NULL
    AND (to_jsonb(NEW)-ARRAY['batch_status','approved_by','approved_at'])
      IS NOT DISTINCT FROM (to_jsonb(OLD)-ARRAY['batch_status','approved_by','approved_at'])
 THEN RETURN NEW; END IF;
 IF OLD.batch_status IN('APPROVED','PARTIALLY_SETTLED')
    AND NEW.batch_status IN('PARTIALLY_SETTLED','SETTLED')
    AND NEW.approved_by=OLD.approved_by AND NEW.approved_at=OLD.approved_at
    AND (to_jsonb(NEW)-'batch_status') IS NOT DISTINCT FROM (to_jsonb(OLD)-'batch_status')
 THEN RETURN NEW; END IF;
 RAISE EXCEPTION 'Invalid payroll payment batch transition';
END $$;
CREATE TRIGGER trg_payroll_payment_batch_lifecycle
 BEFORE UPDATE OR DELETE ON payroll_payment_batches
 FOR EACH ROW EXECUTE FUNCTION guard_payroll_payment_batch_lifecycle();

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
  THEN RAISE EXCEPTION 'Payment lines can only be created as pending lines in a draft batch'; END IF;
  RETURN NEW;
 END IF;
 SELECT batch_status INTO batch_state FROM payroll_payment_batches
  WHERE tenant_id=OLD.tenant_id AND company_id=OLD.company_id AND id=OLD.batch_id;
 IF OLD.line_status='PENDING' AND NEW.line_status='SETTLED' AND batch_state IN('APPROVED','PARTIALLY_SETTLED')
    AND (NEW.tenant_id,NEW.company_id,NEW.id,NEW.batch_id,NEW.payroll_result_id,NEW.employee_id,
         NEW.employee_number,NEW.employee_name,NEW.currency_code,NEW.payment_amount,NEW.created_at)
      IS NOT DISTINCT FROM
        (OLD.tenant_id,OLD.company_id,OLD.id,OLD.batch_id,OLD.payroll_result_id,OLD.employee_id,
         OLD.employee_number,OLD.employee_name,OLD.currency_code,OLD.payment_amount,OLD.created_at)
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
CREATE TRIGGER trg_payroll_payment_line_lifecycle
 BEFORE INSERT OR UPDATE OR DELETE ON payroll_payment_batch_lines
 FOR EACH ROW EXECUTE FUNCTION guard_payroll_payment_line_lifecycle();

COMMIT;

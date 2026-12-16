BEGIN;

INSERT INTO authorization_permissions(permission_code,description) VALUES
 ('PAYROLL_BANK_ACCOUNT_READ','مشاهده حساب‌های پرداخت پرسنل به‌صورت ماسک‌شده'),
 ('PAYROLL_BANK_ACCOUNT_MANAGE','ثبت و جایگزینی امن حساب پرداخت پرسنل')
ON CONFLICT(permission_code) DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code)
 SELECT 'FINANCE_ADMIN',permission_code FROM authorization_permissions
 WHERE permission_code IN('PAYROLL_BANK_ACCOUNT_READ','PAYROLL_BANK_ACCOUNT_MANAGE')
ON CONFLICT DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code) VALUES
 ('FINANCE_ACCOUNTANT','PAYROLL_BANK_ACCOUNT_READ'),
 ('FINANCE_ACCOUNTANT','PAYROLL_BANK_ACCOUNT_MANAGE')
ON CONFLICT DO NOTHING;

CREATE TABLE employee_payment_accounts(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL,
 company_id uuid NOT NULL,
 employee_id uuid NOT NULL,
 country_code char(2) NOT NULL,
 currency_code char(3) NOT NULL,
 bank_name varchar(160) NOT NULL,
 masked_identifier varchar(80) NOT NULL,
 account_identifier_ciphertext bytea NOT NULL,
 encryption_nonce bytea NOT NULL,
 encryption_tag bytea NOT NULL,
 key_version varchar(40) NOT NULL,
 is_primary boolean NOT NULL DEFAULT true,
 is_active boolean NOT NULL DEFAULT true,
 created_by uuid NOT NULL,
 created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_employee_payment_account_employee FOREIGN KEY(tenant_id,company_id,employee_id)
  REFERENCES employees(tenant_id,company_id,id),
 CONSTRAINT fk_employee_payment_account_creator FOREIGN KEY(tenant_id,company_id,created_by)
  REFERENCES company_memberships(tenant_id,company_id,user_id),
 CONSTRAINT uq_employee_payment_account_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT ck_employee_payment_country CHECK(country_code ~ '^[A-Z]{2}$'),
 CONSTRAINT ck_employee_payment_currency CHECK(currency_code ~ '^[A-Z]{3}$'),
 CONSTRAINT ck_employee_payment_cipher CHECK(octet_length(encryption_nonce)=12 AND octet_length(encryption_tag)=16 AND octet_length(account_identifier_ciphertext)>0),
 CONSTRAINT ck_employee_payment_key_version CHECK(length(key_version) BETWEEN 1 AND 40)
);

CREATE UNIQUE INDEX uq_employee_payment_primary
 ON employee_payment_accounts(tenant_id,company_id,employee_id)
 WHERE is_primary AND is_active;
CREATE INDEX ix_employee_payment_employee
 ON employee_payment_accounts(tenant_id,company_id,employee_id,created_at DESC);

ALTER TABLE employee_payment_accounts ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_employee_payment_accounts ON employee_payment_accounts
 USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid)
 WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);

CREATE OR REPLACE FUNCTION guard_employee_payment_account_lifecycle()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP='DELETE' THEN RAISE EXCEPTION 'Employee payment account history cannot be deleted'; END IF;
 IF TG_OP='UPDATE'
    AND OLD.is_active=true AND NEW.is_active=false
    AND (to_jsonb(NEW)-'is_active') IS NOT DISTINCT FROM (to_jsonb(OLD)-'is_active')
 THEN RETURN NEW; END IF;
 RAISE EXCEPTION 'Employee payment account data is immutable; deactivate and append a replacement';
END $$;
CREATE TRIGGER trg_employee_payment_account_lifecycle
 BEFORE UPDATE OR DELETE ON employee_payment_accounts
 FOR EACH ROW EXECUTE FUNCTION guard_employee_payment_account_lifecycle();

COMMIT;

-- Business partners, cheque instruments and due-date tracking foundation.
-- No journal is posted or payment is initiated by this module.
BEGIN;

INSERT INTO authorization_permissions(permission_code,description) VALUES
 ('PARTNERS_READ','مشاهده پرونده مشتریان و تأمین‌کنندگان'),
 ('PARTNERS_MANAGE','ایجاد و غیرفعال‌سازی طرف حساب‌ها'),
 ('TREASURY_READ','مشاهده چک‌ها و سررسیدهای خزانه'),
 ('TREASURY_MANAGE','ثبت چک و تغییر وضعیت اسناد خزانه')
ON CONFLICT (permission_code) DO NOTHING;

-- Keep the administrator's catalog grant complete as new permissions are introduced.
INSERT INTO role_permissions(role_code,permission_code)
SELECT 'FINANCE_ADMIN',permission_code FROM authorization_permissions
WHERE permission_code IN ('PARTNERS_READ','PARTNERS_MANAGE','TREASURY_READ','TREASURY_MANAGE')
ON CONFLICT DO NOTHING;

INSERT INTO role_permissions(role_code,permission_code) VALUES
 ('FINANCE_VIEWER','PARTNERS_READ'),
 ('FINANCE_VIEWER','TREASURY_READ'),
 ('FINANCE_ACCOUNTANT','PARTNERS_READ'),
 ('FINANCE_ACCOUNTANT','PARTNERS_MANAGE'),
 ('FINANCE_ACCOUNTANT','TREASURY_READ'),
 ('FINANCE_ACCOUNTANT','TREASURY_MANAGE')
ON CONFLICT DO NOTHING;

CREATE TABLE business_partners (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL,
 company_id uuid NOT NULL,
 partner_code varchar(40) NOT NULL,
 display_name varchar(200) NOT NULL,
 partner_type varchar(12) NOT NULL,
 national_id varchar(20),
 economic_code varchar(30),
 phone varchar(40),
 email varchar(254),
 address varchar(500),
 is_active boolean NOT NULL DEFAULT true,
 created_by uuid NOT NULL,
 created_at timestamptz NOT NULL DEFAULT now(),
 updated_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_partner_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT uq_partner_tenant_company_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_partner_code UNIQUE(tenant_id,company_id,partner_code),
 CONSTRAINT ck_partner_type CHECK(partner_type IN ('CUSTOMER','SUPPLIER','BOTH')),
 CONSTRAINT ck_partner_code CHECK(length(btrim(partner_code)) BETWEEN 1 AND 40),
 CONSTRAINT ck_partner_name CHECK(length(btrim(display_name)) BETWEEN 1 AND 200),
 CONSTRAINT ck_partner_email CHECK(email IS NULL OR (position('@' in email)>1 AND position('.' in split_part(email,'@',2))>1))
);
CREATE UNIQUE INDEX uq_partner_national_id ON business_partners(tenant_id,company_id,national_id)
 WHERE national_id IS NOT NULL AND is_active;
CREATE INDEX ix_partners_name ON business_partners(tenant_id,company_id,display_name);

CREATE TABLE treasury_instruments (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL,
 company_id uuid NOT NULL,
 partner_id uuid NOT NULL,
 instrument_type varchar(10) NOT NULL,
 instrument_number varchar(80) NOT NULL,
 bank_name varchar(120) NOT NULL,
 account_number_masked varchar(40),
 issue_date date NOT NULL,
 due_date date NOT NULL,
 amount numeric(28,8) NOT NULL,
 currency_code char(3) NOT NULL,
 instrument_status varchar(12) NOT NULL,
 description varchar(500) NOT NULL DEFAULT '',
 created_by uuid NOT NULL,
 created_at timestamptz NOT NULL DEFAULT now(),
 updated_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_instrument_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT fk_instrument_partner FOREIGN KEY(tenant_id,company_id,partner_id) REFERENCES business_partners(tenant_id,company_id,id),
 CONSTRAINT uq_instrument_tenant_company_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_instrument_number UNIQUE(tenant_id,company_id,instrument_type,instrument_number),
 CONSTRAINT ck_instrument_type CHECK(instrument_type IN ('RECEIVED','PAYABLE')),
 CONSTRAINT ck_instrument_status CHECK(instrument_status IN ('RECEIVED','ISSUED','DEPOSITED','CLEARED','PAID','BOUNCED','CANCELLED')),
 CONSTRAINT ck_instrument_direction_status CHECK(
  (instrument_type='RECEIVED' AND instrument_status IN ('RECEIVED','DEPOSITED','CLEARED','BOUNCED','CANCELLED')) OR
  (instrument_type='PAYABLE' AND instrument_status IN ('ISSUED','PAID','BOUNCED','CANCELLED'))
 ),
 CONSTRAINT ck_instrument_dates CHECK(due_date>=issue_date),
 CONSTRAINT ck_instrument_amount CHECK(amount>0),
 CONSTRAINT ck_instrument_currency CHECK(currency_code ~ '^[A-Z]{3}$'),
 CONSTRAINT ck_instrument_number CHECK(length(btrim(instrument_number)) BETWEEN 1 AND 80),
 CONSTRAINT ck_instrument_bank CHECK(length(btrim(bank_name)) BETWEEN 1 AND 120)
);
CREATE INDEX ix_instruments_due ON treasury_instruments(tenant_id,company_id,due_date,instrument_status);
CREATE INDEX ix_instruments_partner ON treasury_instruments(tenant_id,company_id,partner_id,created_at DESC);

ALTER TABLE business_partners ENABLE ROW LEVEL SECURITY;
ALTER TABLE treasury_instruments ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_business_partners ON business_partners
 USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid)
 WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
CREATE POLICY tenant_isolation_treasury_instruments ON treasury_instruments
 USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid)
 WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);

CREATE OR REPLACE FUNCTION guard_treasury_instrument_status()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF (NEW.tenant_id,NEW.company_id,NEW.partner_id,NEW.instrument_type,NEW.instrument_number,
     NEW.bank_name,NEW.account_number_masked,NEW.issue_date,NEW.due_date,NEW.amount,
     NEW.currency_code,NEW.description,NEW.created_by)
    IS DISTINCT FROM
    (OLD.tenant_id,OLD.company_id,OLD.partner_id,OLD.instrument_type,OLD.instrument_number,
     OLD.bank_name,OLD.account_number_masked,OLD.issue_date,OLD.due_date,OLD.amount,
     OLD.currency_code,OLD.description,OLD.created_by) THEN
   RAISE EXCEPTION 'Treasury instrument source details are immutable; create a correcting instrument';
 END IF;
 IF NEW.instrument_status=OLD.instrument_status THEN RETURN NEW; END IF;
 IF NOT (
   (OLD.instrument_status='RECEIVED' AND NEW.instrument_status IN ('DEPOSITED','CLEARED','BOUNCED','CANCELLED')) OR
   (OLD.instrument_status='DEPOSITED' AND NEW.instrument_status IN ('CLEARED','BOUNCED')) OR
   (OLD.instrument_status='ISSUED' AND NEW.instrument_status IN ('PAID','BOUNCED','CANCELLED'))
 ) THEN
   RAISE EXCEPTION 'Invalid treasury instrument status transition: % -> %',OLD.instrument_status,NEW.instrument_status;
 END IF;
 NEW.updated_at=now();
 RETURN NEW;
END $$;
CREATE TRIGGER trg_guard_treasury_instrument_status
BEFORE UPDATE ON treasury_instruments FOR EACH ROW EXECUTE FUNCTION guard_treasury_instrument_status();

COMMIT;

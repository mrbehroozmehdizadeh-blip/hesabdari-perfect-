-- Sales/purchase invoices, append-only settlement allocations and receivable/payable aging.
-- This module records commercial documents; it does not post accounting journals.
BEGIN;

INSERT INTO authorization_permissions(permission_code,description) VALUES
 ('INVOICES_READ','مشاهده فاکتورهای فروش و خرید و مانده‌ها'),
 ('INVOICES_MANAGE','ثبت فاکتورهای فروش و خرید'),
 ('INVOICE_SETTLEMENTS_MANAGE','ثبت دریافت و پرداخت بابت فاکتور')
ON CONFLICT(permission_code) DO NOTHING;

INSERT INTO role_permissions(role_code,permission_code)
SELECT 'FINANCE_ADMIN',permission_code FROM authorization_permissions
WHERE permission_code IN ('INVOICES_READ','INVOICES_MANAGE','INVOICE_SETTLEMENTS_MANAGE')
ON CONFLICT DO NOTHING;

INSERT INTO role_permissions(role_code,permission_code) VALUES
 ('FINANCE_VIEWER','INVOICES_READ'),
 ('FINANCE_ACCOUNTANT','INVOICES_READ'),
 ('FINANCE_ACCOUNTANT','INVOICES_MANAGE'),
 ('FINANCE_ACCOUNTANT','INVOICE_SETTLEMENTS_MANAGE')
ON CONFLICT DO NOTHING;

CREATE TABLE invoice_documents(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL,
 company_id uuid NOT NULL,
 partner_id uuid NOT NULL,
 invoice_type varchar(8) NOT NULL,
 invoice_number varchar(60) NOT NULL,
 invoice_date date NOT NULL,
 due_date date NOT NULL,
 currency_code char(3) NOT NULL,
 subtotal numeric(28,8) NOT NULL,
 discount_total numeric(28,8) NOT NULL,
 tax_total numeric(28,8) NOT NULL,
 grand_total numeric(28,8) NOT NULL,
 invoice_status varchar(10) NOT NULL DEFAULT 'ISSUED',
 description varchar(500) NOT NULL DEFAULT '',
 created_by uuid NOT NULL,
 created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_invoice_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT fk_invoice_partner FOREIGN KEY(tenant_id,company_id,partner_id) REFERENCES business_partners(tenant_id,company_id,id),
 CONSTRAINT uq_invoice_tenant_company_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_invoice_number UNIQUE(tenant_id,company_id,invoice_type,invoice_number),
 CONSTRAINT ck_invoice_type CHECK(invoice_type IN ('SALE','PURCHASE')),
 CONSTRAINT ck_invoice_status CHECK(invoice_status IN ('ISSUED')),
 CONSTRAINT ck_invoice_dates CHECK(due_date>=invoice_date),
 CONSTRAINT ck_invoice_currency CHECK(currency_code ~ '^[A-Z]{3}$'),
 CONSTRAINT ck_invoice_amounts CHECK(subtotal>=0 AND discount_total>=0 AND discount_total<=subtotal AND tax_total>=0 AND grand_total>0 AND grand_total=subtotal-discount_total+tax_total),
 CONSTRAINT ck_invoice_number CHECK(length(btrim(invoice_number)) BETWEEN 1 AND 60)
);
CREATE INDEX ix_invoice_partner_date ON invoice_documents(tenant_id,company_id,partner_id,invoice_date DESC);
CREATE INDEX ix_invoice_due ON invoice_documents(tenant_id,company_id,due_date,invoice_type);

CREATE TABLE invoice_lines(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL,
 company_id uuid NOT NULL,
 invoice_id uuid NOT NULL,
 line_number integer NOT NULL,
 description varchar(300) NOT NULL,
 quantity numeric(18,6) NOT NULL,
 unit_price numeric(28,8) NOT NULL,
 discount_amount numeric(28,8) NOT NULL DEFAULT 0,
 tax_rate numeric(9,6) NOT NULL DEFAULT 0,
 tax_amount numeric(28,8) NOT NULL,
 line_total numeric(28,8) NOT NULL,
 CONSTRAINT fk_invoice_line_document FOREIGN KEY(tenant_id,company_id,invoice_id) REFERENCES invoice_documents(tenant_id,company_id,id),
 CONSTRAINT uq_invoice_line_number UNIQUE(tenant_id,company_id,invoice_id,line_number),
 CONSTRAINT ck_invoice_line_number CHECK(line_number>0),
 CONSTRAINT ck_invoice_line_values CHECK(quantity>0 AND unit_price>=0 AND discount_amount>=0 AND tax_rate BETWEEN 0 AND 100 AND tax_amount>=0 AND line_total>0)
);
CREATE INDEX ix_invoice_lines_document ON invoice_lines(tenant_id,company_id,invoice_id,line_number);

CREATE TABLE invoice_settlements(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL,
 company_id uuid NOT NULL,
 invoice_id uuid NOT NULL,
 settlement_date date NOT NULL,
 amount numeric(28,8) NOT NULL,
 reference varchar(120) NOT NULL DEFAULT '',
 description varchar(300) NOT NULL DEFAULT '',
 created_by uuid NOT NULL,
 created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_invoice_settlement_document FOREIGN KEY(tenant_id,company_id,invoice_id) REFERENCES invoice_documents(tenant_id,company_id,id),
 CONSTRAINT ck_invoice_settlement_amount CHECK(amount>0)
);
CREATE INDEX ix_invoice_settlement_invoice ON invoice_settlements(tenant_id,company_id,invoice_id,settlement_date);

ALTER TABLE invoice_documents ENABLE ROW LEVEL SECURITY;
ALTER TABLE invoice_lines ENABLE ROW LEVEL SECURITY;
ALTER TABLE invoice_settlements ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_invoice_documents ON invoice_documents
 USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid)
 WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
CREATE POLICY tenant_isolation_invoice_lines ON invoice_lines
 USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid)
 WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
CREATE POLICY tenant_isolation_invoice_settlements ON invoice_settlements
 USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid)
 WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);

CREATE OR REPLACE FUNCTION reject_invoice_source_mutation()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 RAISE EXCEPTION 'Issued invoice source records are immutable; use an authorized correcting workflow';
END $$;
CREATE TRIGGER trg_invoice_document_immutable BEFORE UPDATE OR DELETE ON invoice_documents
 FOR EACH ROW EXECUTE FUNCTION reject_invoice_source_mutation();
CREATE TRIGGER trg_invoice_line_immutable BEFORE UPDATE OR DELETE ON invoice_lines
 FOR EACH ROW EXECUTE FUNCTION reject_invoice_source_mutation();

CREATE OR REPLACE FUNCTION guard_invoice_settlement()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE invoice_total numeric(28,8); paid_total numeric(28,8);
BEGIN
 IF TG_OP<>'INSERT' THEN
  RAISE EXCEPTION 'Invoice settlements are append-only';
 END IF;
 SELECT grand_total INTO invoice_total FROM invoice_documents
  WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id AND id=NEW.invoice_id FOR UPDATE;
 IF invoice_total IS NULL THEN RAISE EXCEPTION 'Invoice not found in tenant/company scope'; END IF;
 SELECT coalesce(sum(amount),0) INTO paid_total FROM invoice_settlements
  WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id AND invoice_id=NEW.invoice_id;
 IF paid_total+NEW.amount>invoice_total THEN
  RAISE EXCEPTION 'Settlement exceeds outstanding invoice balance';
 END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_guard_invoice_settlement BEFORE INSERT OR UPDATE OR DELETE ON invoice_settlements
 FOR EACH ROW EXECUTE FUNCTION guard_invoice_settlement();

COMMIT;

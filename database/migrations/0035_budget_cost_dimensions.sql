-- Budget control and cost accounting dimensions integrated into posted journal lines.
BEGIN;
CREATE TABLE cost_centers(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,
 parent_center_id uuid,center_code varchar(40) NOT NULL,center_name varchar(180) NOT NULL,
 is_active boolean NOT NULL DEFAULT true,created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_cost_center_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT fk_cost_center_parent FOREIGN KEY(tenant_id,company_id,parent_center_id) REFERENCES cost_centers(tenant_id,company_id,id),
 CONSTRAINT uq_cost_center_tenant_company_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_cost_center_code UNIQUE(tenant_id,company_id,center_code),
 CONSTRAINT ck_cost_center_code CHECK(length(btrim(center_code))>0),
 CONSTRAINT ck_cost_center_name CHECK(length(btrim(center_name))>0),
 CONSTRAINT ck_cost_center_not_self CHECK(parent_center_id IS NULL OR parent_center_id<>id)
);
CREATE TABLE cost_elements(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,
 element_code varchar(40) NOT NULL,element_name varchar(180) NOT NULL,
 element_type varchar(16) NOT NULL,is_active boolean NOT NULL DEFAULT true,created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_cost_element_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT uq_cost_element_tenant_company_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_cost_element_code UNIQUE(tenant_id,company_id,element_code),
 CONSTRAINT ck_cost_element_type CHECK(element_type IN('MATERIAL','LABOR','OVERHEAD','SUBCONTRACT','OTHER')),
 CONSTRAINT ck_cost_element_code CHECK(length(btrim(element_code))>0),
 CONSTRAINT ck_cost_element_name CHECK(length(btrim(element_name))>0)
);
ALTER TABLE journal_lines ADD COLUMN cost_center_id uuid;
ALTER TABLE journal_lines ADD COLUMN cost_element_id uuid;
ALTER TABLE journal_lines ADD CONSTRAINT fk_journal_line_cost_center
 FOREIGN KEY(tenant_id,company_id,cost_center_id) REFERENCES cost_centers(tenant_id,company_id,id);
ALTER TABLE journal_lines ADD CONSTRAINT fk_journal_line_cost_element
 FOREIGN KEY(tenant_id,company_id,cost_element_id) REFERENCES cost_elements(tenant_id,company_id,id);
CREATE INDEX ix_journal_lines_cost_dimensions ON journal_lines(tenant_id,company_id,cost_center_id,cost_element_id);

CREATE TABLE budget_headers(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,
 budget_code varchar(40) NOT NULL,budget_name varchar(180) NOT NULL,fiscal_year integer NOT NULL,
 version_code varchar(24) NOT NULL DEFAULT 'BASE',start_date date NOT NULL,end_date date NOT NULL,
 budget_status varchar(12) NOT NULL DEFAULT 'DRAFT',description varchar(500) NOT NULL DEFAULT '',
 created_by uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT now(),
 submitted_by uuid,submitted_at timestamptz,approved_by uuid,approved_at timestamptz,closed_by uuid,closed_at timestamptz,
 CONSTRAINT fk_budget_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT uq_budget_tenant_company_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_budget_code_version UNIQUE(tenant_id,company_id,budget_code,version_code),
 CONSTRAINT ck_budget_year CHECK(fiscal_year BETWEEN 1300 AND 1600),
 CONSTRAINT ck_budget_dates CHECK(end_date>=start_date),
 CONSTRAINT ck_budget_status CHECK(budget_status IN('DRAFT','SUBMITTED','APPROVED','CLOSED')),
 CONSTRAINT ck_budget_lifecycle_metadata CHECK(
  (budget_status='DRAFT' AND submitted_by IS NULL AND submitted_at IS NULL AND approved_by IS NULL AND approved_at IS NULL AND closed_by IS NULL AND closed_at IS NULL) OR
  (budget_status='SUBMITTED' AND submitted_by IS NOT NULL AND submitted_at IS NOT NULL AND approved_by IS NULL AND approved_at IS NULL AND closed_by IS NULL AND closed_at IS NULL) OR
  (budget_status='APPROVED' AND submitted_by IS NOT NULL AND submitted_at IS NOT NULL AND approved_by IS NOT NULL AND approved_at IS NOT NULL AND closed_by IS NULL AND closed_at IS NULL AND submitted_by<>approved_by) OR
  (budget_status='CLOSED' AND submitted_by IS NOT NULL AND submitted_at IS NOT NULL AND approved_by IS NOT NULL AND approved_at IS NOT NULL AND closed_by IS NOT NULL AND closed_at IS NOT NULL AND submitted_by<>approved_by)
 )
);
CREATE TABLE budget_lines(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,budget_id uuid NOT NULL,
 fiscal_period_id uuid NOT NULL,account_id uuid NOT NULL,cost_center_id uuid,cost_element_id uuid,
 budget_amount numeric(28,8) NOT NULL,description varchar(300) NOT NULL DEFAULT '',
 created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_budget_line_header FOREIGN KEY(tenant_id,company_id,budget_id) REFERENCES budget_headers(tenant_id,company_id,id),
 CONSTRAINT fk_budget_line_period FOREIGN KEY(tenant_id,company_id,fiscal_period_id) REFERENCES fiscal_periods(tenant_id,company_id,id),
 CONSTRAINT fk_budget_line_account FOREIGN KEY(tenant_id,company_id,account_id) REFERENCES accounts(tenant_id,company_id,id),
 CONSTRAINT fk_budget_line_cost_center FOREIGN KEY(tenant_id,company_id,cost_center_id) REFERENCES cost_centers(tenant_id,company_id,id),
 CONSTRAINT fk_budget_line_cost_element FOREIGN KEY(tenant_id,company_id,cost_element_id) REFERENCES cost_elements(tenant_id,company_id,id),
 CONSTRAINT uq_budget_line_dimensions UNIQUE NULLS NOT DISTINCT(tenant_id,company_id,budget_id,fiscal_period_id,account_id,cost_center_id,cost_element_id),
 CONSTRAINT ck_budget_line_amount CHECK(budget_amount>=0)
);
CREATE INDEX ix_budget_headers_year ON budget_headers(tenant_id,company_id,fiscal_year,budget_status);
CREATE INDEX ix_budget_lines_budget ON budget_lines(tenant_id,company_id,budget_id,fiscal_period_id);

ALTER TABLE cost_centers ENABLE ROW LEVEL SECURITY;
ALTER TABLE cost_elements ENABLE ROW LEVEL SECURITY;
ALTER TABLE budget_headers ENABLE ROW LEVEL SECURITY;
ALTER TABLE budget_lines ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_cost_centers ON cost_centers USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
CREATE POLICY tenant_cost_elements ON cost_elements USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
CREATE POLICY tenant_budget_headers ON budget_headers USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
CREATE POLICY tenant_budget_lines ON budget_lines USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);

CREATE OR REPLACE FUNCTION guard_budget_header_lifecycle()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP='DELETE' THEN
  IF OLD.budget_status<>'DRAFT' THEN RAISE EXCEPTION 'Submitted budgets cannot be deleted'; END IF;
  RETURN OLD;
 END IF;
 IF (NEW.tenant_id,NEW.company_id,NEW.budget_code,NEW.budget_name,NEW.fiscal_year,NEW.version_code,NEW.start_date,NEW.end_date,NEW.created_by)
  IS DISTINCT FROM (OLD.tenant_id,OLD.company_id,OLD.budget_code,OLD.budget_name,OLD.fiscal_year,OLD.version_code,OLD.start_date,OLD.end_date,OLD.created_by)
  AND OLD.budget_status<>'DRAFT' THEN RAISE EXCEPTION 'Submitted budget definition is immutable'; END IF;
 IF NEW.budget_status=OLD.budget_status THEN
  IF OLD.budget_status<>'DRAFT' THEN RAISE EXCEPTION 'Only lifecycle transitions are allowed after submission'; END IF;
 ELSIF OLD.budget_status='DRAFT' AND NEW.budget_status='SUBMITTED' THEN
  IF NEW.submitted_by IS NULL OR NEW.submitted_at IS NULL THEN RAISE EXCEPTION 'Budget submission metadata is required'; END IF;
 ELSIF OLD.budget_status='SUBMITTED' AND NEW.budget_status='APPROVED' THEN
  IF NEW.approved_by IS NULL OR NEW.approved_at IS NULL OR NEW.approved_by=OLD.submitted_by THEN RAISE EXCEPTION 'Budget approval requires a different approver'; END IF;
 ELSIF OLD.budget_status='APPROVED' AND NEW.budget_status='CLOSED' THEN
  IF NEW.closed_by IS NULL OR NEW.closed_at IS NULL THEN RAISE EXCEPTION 'Budget close metadata is required'; END IF;
 ELSE RAISE EXCEPTION 'Invalid budget lifecycle transition'; END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_budget_header_lifecycle BEFORE UPDATE OR DELETE ON budget_headers FOR EACH ROW EXECUTE FUNCTION guard_budget_header_lifecycle();

CREATE OR REPLACE FUNCTION guard_budget_line_mutation()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE t uuid; c uuid; b uuid; status varchar(12); s date; e date; ps date; pe date; cls varchar(12); active boolean;
BEGIN
 IF TG_OP='DELETE' THEN t:=OLD.tenant_id;c:=OLD.company_id;b:=OLD.budget_id;
 ELSE t:=NEW.tenant_id;c:=NEW.company_id;b:=NEW.budget_id; END IF;
 SELECT budget_status,start_date,end_date INTO status,s,e FROM budget_headers WHERE tenant_id=t AND company_id=c AND id=b FOR UPDATE;
 IF NOT FOUND OR status<>'DRAFT' THEN RAISE EXCEPTION 'Budget lines can only change while the budget is draft'; END IF;
 IF TG_OP='DELETE' THEN RETURN OLD; END IF;
 SELECT starts_on,ends_on INTO ps,pe FROM fiscal_periods WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id AND id=NEW.fiscal_period_id;
 IF NOT FOUND OR ps<s OR pe>e THEN RAISE EXCEPTION 'Budget fiscal period must be inside the budget date range'; END IF;
 SELECT account_class INTO cls FROM accounts WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id AND id=NEW.account_id AND is_active AND is_postable;
 IF cls NOT IN('EXPENSE','REVENUE') OR cls IS NULL THEN RAISE EXCEPTION 'Budget lines require an active postable expense or revenue account'; END IF;
 IF NEW.cost_center_id IS NOT NULL THEN SELECT is_active INTO active FROM cost_centers WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id AND id=NEW.cost_center_id;IF active IS DISTINCT FROM true THEN RAISE EXCEPTION 'Budget cost center is inactive or invalid';END IF;END IF;
 IF NEW.cost_element_id IS NOT NULL THEN SELECT is_active INTO active FROM cost_elements WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id AND id=NEW.cost_element_id;IF active IS DISTINCT FROM true THEN RAISE EXCEPTION 'Budget cost element is inactive or invalid';END IF;END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_budget_line_mutation BEFORE INSERT OR UPDATE OR DELETE ON budget_lines FOR EACH ROW EXECUTE FUNCTION guard_budget_line_mutation();

CREATE OR REPLACE FUNCTION guard_journal_line_cost_dimensions()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE active boolean;
BEGIN
 IF NEW.cost_center_id IS NOT NULL THEN
  SELECT is_active INTO active FROM cost_centers WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id AND id=NEW.cost_center_id;
  IF active IS DISTINCT FROM true THEN RAISE EXCEPTION 'Journal cost center is inactive or invalid'; END IF;
 END IF;
 IF NEW.cost_element_id IS NOT NULL THEN
  SELECT is_active INTO active FROM cost_elements WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id AND id=NEW.cost_element_id;
  IF active IS DISTINCT FROM true THEN RAISE EXCEPTION 'Journal cost element is inactive or invalid'; END IF;
 END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_journal_line_cost_dimensions BEFORE INSERT OR UPDATE OF cost_center_id,cost_element_id ON journal_lines FOR EACH ROW EXECUTE FUNCTION guard_journal_line_cost_dimensions();

INSERT INTO authorization_permissions(permission_code,description) VALUES
 ('BUDGETS_READ','مشاهده بودجه و انحراف عملکرد'),
 ('BUDGETS_MANAGE','ایجاد و ویرایش پیش‌نویس بودجه'),
 ('BUDGETS_APPROVE','تأیید مستقل و بستن بودجه'),
 ('COST_CENTERS_READ','مشاهده مراکز هزینه'),
 ('COST_CENTERS_MANAGE','مدیریت مراکز هزینه'),
 ('COST_ELEMENTS_READ','مشاهده عناصر هزینه'),
 ('COST_ELEMENTS_MANAGE','مدیریت عناصر هزینه')
 ON CONFLICT(permission_code) DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code)
 SELECT 'FINANCE_ADMIN',permission_code FROM authorization_permissions WHERE permission_code IN('BUDGETS_READ','BUDGETS_MANAGE','BUDGETS_APPROVE','COST_CENTERS_READ','COST_CENTERS_MANAGE','COST_ELEMENTS_READ','COST_ELEMENTS_MANAGE') ON CONFLICT DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code) VALUES
 ('FINANCE_VIEWER','BUDGETS_READ'),('FINANCE_VIEWER','COST_CENTERS_READ'),('FINANCE_VIEWER','COST_ELEMENTS_READ'),
 ('FINANCE_ACCOUNTANT','BUDGETS_READ'),('FINANCE_ACCOUNTANT','BUDGETS_MANAGE'),
 ('FINANCE_ACCOUNTANT','COST_CENTERS_READ'),('FINANCE_ACCOUNTANT','COST_CENTERS_MANAGE'),
 ('FINANCE_ACCOUNTANT','COST_ELEMENTS_READ'),('FINANCE_ACCOUNTANT','COST_ELEMENTS_MANAGE')
 ON CONFLICT DO NOTHING;
COMMIT;

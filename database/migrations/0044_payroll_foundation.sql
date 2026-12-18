BEGIN;
INSERT INTO authorization_permissions(permission_code,description) VALUES
 ('PAYROLL_READ','مشاهده اطلاعات پرسنلی و ساختار حقوق'),
 ('PAYROLL_MANAGE','مدیریت پرسنل، قراردادها و اجزای حقوق')
ON CONFLICT(permission_code) DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code)
 SELECT 'FINANCE_ADMIN',permission_code FROM authorization_permissions WHERE permission_code IN('PAYROLL_READ','PAYROLL_MANAGE') ON CONFLICT DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code) VALUES('FINANCE_ACCOUNTANT','PAYROLL_READ'),('FINANCE_ACCOUNTANT','PAYROLL_MANAGE') ON CONFLICT DO NOTHING;

CREATE TABLE employees(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,
 employee_number varchar(40) NOT NULL,first_name varchar(100) NOT NULL,last_name varchar(100) NOT NULL,
 work_email varchar(254),work_phone varchar(40),hire_date date NOT NULL,
 employee_status varchar(12) NOT NULL DEFAULT 'ACTIVE',
 created_by uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT now(),updated_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_employee_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT uq_employee_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_employee_number UNIQUE(tenant_id,company_id,employee_number),
 CONSTRAINT ck_employee_number CHECK(length(trim(employee_number)) BETWEEN 1 AND 40),
 CONSTRAINT ck_employee_name CHECK(length(trim(first_name))>0 AND length(trim(last_name))>0),
 CONSTRAINT ck_employee_status CHECK(employee_status IN('ACTIVE','INACTIVE','TERMINATED'))
);
ALTER TABLE employees ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_employees ON employees USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);

CREATE TABLE employment_contracts(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,employee_id uuid NOT NULL,
 contract_number varchar(60) NOT NULL,contract_type varchar(16) NOT NULL,salary_basis varchar(10) NOT NULL,
 start_date date NOT NULL,end_date date,base_salary numeric(28,8) NOT NULL,currency_code varchar(3) NOT NULL,
 work_days_per_month numeric(6,2) NOT NULL DEFAULT 26,work_hours_per_month numeric(8,2) NOT NULL DEFAULT 220,
 cost_center_id uuid NOT NULL,contract_status varchar(10) NOT NULL DEFAULT 'DRAFT',
 created_by uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT now(),
 activated_by uuid,activated_at timestamptz,closed_by uuid,closed_at timestamptz,
 CONSTRAINT fk_contract_employee FOREIGN KEY(tenant_id,company_id,employee_id) REFERENCES employees(tenant_id,company_id,id),
 CONSTRAINT fk_contract_cost_center FOREIGN KEY(tenant_id,company_id,cost_center_id) REFERENCES cost_centers(tenant_id,company_id,id),
 CONSTRAINT uq_contract_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_contract_number UNIQUE(tenant_id,company_id,contract_number),
 CONSTRAINT ck_contract_type CHECK(contract_type IN('PERMANENT','FIXED_TERM','PROJECT','HOURLY')),
 CONSTRAINT ck_contract_salary_basis CHECK(salary_basis IN('MONTHLY','DAILY','HOURLY')),
 CONSTRAINT ck_contract_dates CHECK(end_date IS NULL OR end_date>=start_date),
 CONSTRAINT ck_contract_salary CHECK(base_salary>0 AND work_days_per_month>0 AND work_days_per_month<=31 AND work_hours_per_month>0 AND work_hours_per_month<=744),
 CONSTRAINT ck_contract_status CHECK((contract_status='DRAFT' AND activated_by IS NULL AND activated_at IS NULL AND closed_by IS NULL AND closed_at IS NULL) OR (contract_status='ACTIVE' AND activated_by IS NOT NULL AND activated_at IS NOT NULL AND closed_by IS NULL AND closed_at IS NULL) OR (contract_status='CLOSED' AND activated_by IS NOT NULL AND activated_at IS NOT NULL AND closed_by IS NOT NULL AND closed_at IS NOT NULL))
);
CREATE UNIQUE INDEX uq_employee_active_contract ON employment_contracts(tenant_id,company_id,employee_id) WHERE contract_status='ACTIVE';
CREATE INDEX ix_contract_employee_dates ON employment_contracts(tenant_id,company_id,employee_id,start_date DESC);
ALTER TABLE employment_contracts ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_employment_contracts ON employment_contracts USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);

CREATE OR REPLACE FUNCTION guard_employment_contract_lifecycle()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP='INSERT' THEN
  IF NEW.contract_status<>'DRAFT' OR NEW.activated_by IS NOT NULL OR NEW.activated_at IS NOT NULL OR NEW.closed_by IS NOT NULL OR NEW.closed_at IS NOT NULL THEN RAISE EXCEPTION 'Employment contracts must start as DRAFT'; END IF;
  RETURN NEW;
 END IF;
 IF TG_OP='DELETE' THEN
  IF OLD.contract_status<>'DRAFT' THEN RAISE EXCEPTION 'Only draft employment contracts can be deleted'; END IF;
  RETURN OLD;
 END IF;
 IF OLD.contract_status='DRAFT' AND NEW.contract_status='DRAFT' THEN
  IF (NEW.tenant_id,NEW.company_id,NEW.id,NEW.created_by,NEW.created_at) IS DISTINCT FROM (OLD.tenant_id,OLD.company_id,OLD.id,OLD.created_by,OLD.created_at) THEN RAISE EXCEPTION 'Employment contract identity is immutable'; END IF;
  RETURN NEW;
 ELSIF OLD.contract_status='DRAFT' AND NEW.contract_status='ACTIVE' THEN
  IF NEW.activated_by IS NULL OR NEW.activated_at IS NULL OR NEW.closed_by IS NOT NULL OR NEW.closed_at IS NOT NULL THEN RAISE EXCEPTION 'Contract activation metadata is required'; END IF;
  IF NOT EXISTS(SELECT 1 FROM employees e WHERE e.tenant_id=NEW.tenant_id AND e.company_id=NEW.company_id AND e.id=NEW.employee_id AND e.employee_status='ACTIVE') THEN RAISE EXCEPTION 'Only active employees can have active contracts'; END IF;
  IF NOT EXISTS(SELECT 1 FROM cost_centers cc WHERE cc.tenant_id=NEW.tenant_id AND cc.company_id=NEW.company_id AND cc.id=NEW.cost_center_id AND cc.is_active) THEN RAISE EXCEPTION 'An active cost center is required for contract activation'; END IF;
  IF (NEW.employee_id,NEW.contract_number,NEW.contract_type,NEW.salary_basis,NEW.start_date,NEW.end_date,NEW.base_salary,NEW.currency_code,NEW.work_days_per_month,NEW.work_hours_per_month,NEW.cost_center_id) IS DISTINCT FROM (OLD.employee_id,OLD.contract_number,OLD.contract_type,OLD.salary_basis,OLD.start_date,OLD.end_date,OLD.base_salary,OLD.currency_code,OLD.work_days_per_month,OLD.work_hours_per_month,OLD.cost_center_id) THEN RAISE EXCEPTION 'Contract terms cannot change during activation'; END IF;
  RETURN NEW;
 ELSIF OLD.contract_status='ACTIVE' AND NEW.contract_status='CLOSED' THEN
  IF NEW.closed_by IS NULL OR NEW.closed_at IS NULL THEN RAISE EXCEPTION 'Contract closure metadata is required'; END IF;
  IF (NEW.employee_id,NEW.contract_number,NEW.contract_type,NEW.salary_basis,NEW.start_date,NEW.end_date,NEW.base_salary,NEW.currency_code,NEW.work_days_per_month,NEW.work_hours_per_month,NEW.cost_center_id,NEW.activated_by,NEW.activated_at) IS DISTINCT FROM (OLD.employee_id,OLD.contract_number,OLD.contract_type,OLD.salary_basis,OLD.start_date,OLD.end_date,OLD.base_salary,OLD.currency_code,OLD.work_days_per_month,OLD.work_hours_per_month,OLD.cost_center_id,OLD.activated_by,OLD.activated_at) THEN RAISE EXCEPTION 'Active contract terms are immutable'; END IF;
  RETURN NEW;
 END IF;
 RAISE EXCEPTION 'Invalid employment contract transition';
END $$;
CREATE TRIGGER trg_employment_contract_lifecycle BEFORE INSERT OR UPDATE OR DELETE ON employment_contracts FOR EACH ROW EXECUTE FUNCTION guard_employment_contract_lifecycle();

CREATE TABLE payroll_components(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,
 component_code varchar(40) NOT NULL,component_name varchar(120) NOT NULL,
 component_type varchar(24) NOT NULL,calculation_method varchar(24) NOT NULL,
 default_amount numeric(28,8) NOT NULL DEFAULT 0,percentage_rate numeric(12,8) NOT NULL DEFAULT 0,
 is_taxable boolean NOT NULL DEFAULT false,is_insurable boolean NOT NULL DEFAULT false,
 is_active boolean NOT NULL DEFAULT true,effective_from date NOT NULL,effective_to date,
 created_by uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT now(),updated_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_payroll_component_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT uq_payroll_component_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_payroll_component_code UNIQUE(tenant_id,company_id,component_code),
 CONSTRAINT ck_payroll_component_type CHECK(component_type IN('EARNING','DEDUCTION','EMPLOYER_CONTRIBUTION')),
 CONSTRAINT ck_payroll_component_method CHECK(calculation_method IN('FIXED','PERCENT_OF_BASE','DAILY_RATE','HOURLY_RATE')),
 CONSTRAINT ck_payroll_component_values CHECK(default_amount>=0 AND percentage_rate>=0 AND percentage_rate<=100),
 CONSTRAINT ck_payroll_component_dates CHECK(effective_to IS NULL OR effective_to>=effective_from)
);
ALTER TABLE payroll_components ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_payroll_components ON payroll_components USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);

CREATE TABLE employee_salary_components(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,
 employee_id uuid NOT NULL,contract_id uuid NOT NULL,component_id uuid NOT NULL,
 amount numeric(28,8) NOT NULL DEFAULT 0,percentage_rate numeric(12,8) NOT NULL DEFAULT 0,
 effective_from date NOT NULL,effective_to date,assignment_status varchar(8) NOT NULL DEFAULT 'ACTIVE',
 created_by uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT now(),ended_by uuid,ended_at timestamptz,
 CONSTRAINT fk_salary_component_employee FOREIGN KEY(tenant_id,company_id,employee_id) REFERENCES employees(tenant_id,company_id,id),
 CONSTRAINT fk_salary_component_contract FOREIGN KEY(tenant_id,company_id,contract_id) REFERENCES employment_contracts(tenant_id,company_id,id),
 CONSTRAINT fk_salary_component_component FOREIGN KEY(tenant_id,company_id,component_id) REFERENCES payroll_components(tenant_id,company_id,id),
 CONSTRAINT uq_employee_salary_component_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT ck_employee_salary_component_values CHECK(amount>=0 AND percentage_rate>=0 AND percentage_rate<=100),
 CONSTRAINT ck_employee_salary_component_dates CHECK(effective_to IS NULL OR effective_to>=effective_from),
 CONSTRAINT ck_employee_salary_component_status CHECK((assignment_status='ACTIVE' AND ended_by IS NULL AND ended_at IS NULL) OR (assignment_status='ENDED' AND ended_by IS NOT NULL AND ended_at IS NOT NULL))
);
CREATE UNIQUE INDEX uq_active_employee_salary_component ON employee_salary_components(tenant_id,company_id,contract_id,component_id) WHERE assignment_status='ACTIVE';
ALTER TABLE employee_salary_components ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_employee_salary_components ON employee_salary_components USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);

CREATE OR REPLACE FUNCTION guard_employee_salary_component_lifecycle()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP='INSERT' THEN
  IF NEW.assignment_status<>'ACTIVE' OR NEW.ended_by IS NOT NULL OR NEW.ended_at IS NOT NULL THEN RAISE EXCEPTION 'Salary component assignment must start ACTIVE'; END IF;
  IF NOT EXISTS(SELECT 1 FROM employment_contracts c JOIN payroll_components p ON p.tenant_id=c.tenant_id AND p.company_id=c.company_id WHERE c.tenant_id=NEW.tenant_id AND c.company_id=NEW.company_id AND c.id=NEW.contract_id AND c.employee_id=NEW.employee_id AND c.contract_status='ACTIVE' AND NEW.effective_from>=c.start_date AND (c.end_date IS NULL OR NEW.effective_to IS NOT NULL AND NEW.effective_to<=c.end_date) AND p.id=NEW.component_id AND p.is_active AND NEW.effective_from>=p.effective_from AND (p.effective_to IS NULL OR NEW.effective_to IS NOT NULL AND NEW.effective_to<=p.effective_to)) THEN RAISE EXCEPTION 'Salary component assignment must match an active contract and effective component period'; END IF;
  RETURN NEW;
 END IF;
 IF TG_OP='DELETE' THEN RAISE EXCEPTION 'Salary component assignments cannot be deleted'; END IF;
 IF OLD.assignment_status='ACTIVE' AND NEW.assignment_status='ENDED' THEN
  IF NEW.ended_by IS NULL OR NEW.ended_at IS NULL OR (NEW.tenant_id,NEW.company_id,NEW.id,NEW.employee_id,NEW.contract_id,NEW.component_id,NEW.amount,NEW.percentage_rate,NEW.effective_from,NEW.effective_to,NEW.created_by,NEW.created_at) IS DISTINCT FROM (OLD.tenant_id,OLD.company_id,OLD.id,OLD.employee_id,OLD.contract_id,OLD.component_id,OLD.amount,OLD.percentage_rate,OLD.effective_from,OLD.effective_to,OLD.created_by,OLD.created_at) THEN RAISE EXCEPTION 'Salary component assignment can only be ended without changing terms'; END IF;
  RETURN NEW;
 END IF;
 RAISE EXCEPTION 'Invalid salary component assignment transition';
END $$;
CREATE TRIGGER trg_employee_salary_component_lifecycle BEFORE INSERT OR UPDATE OR DELETE ON employee_salary_components FOR EACH ROW EXECUTE FUNCTION guard_employee_salary_component_lifecycle();
COMMIT;
BEGIN;
CREATE TABLE payroll_periods(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,period_code varchar(40) NOT NULL,
 fiscal_period_id uuid NOT NULL,period_start date NOT NULL,period_end date NOT NULL,payment_date date NOT NULL,
 period_status varchar(8) NOT NULL DEFAULT 'OPEN',created_by uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT now(),closed_by uuid,closed_at timestamptz,
 CONSTRAINT fk_payroll_period_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT fk_payroll_period_fiscal FOREIGN KEY(tenant_id,company_id,fiscal_period_id) REFERENCES fiscal_periods(tenant_id,company_id,id),
 CONSTRAINT uq_payroll_period_id UNIQUE(tenant_id,company_id,id),CONSTRAINT uq_payroll_period_code UNIQUE(tenant_id,company_id,period_code),
 CONSTRAINT ck_payroll_period_dates CHECK(period_end>=period_start AND payment_date>=period_start),
 CONSTRAINT ck_payroll_period_status CHECK((period_status='OPEN' AND closed_by IS NULL AND closed_at IS NULL) OR (period_status='CLOSED' AND closed_by IS NOT NULL AND closed_at IS NOT NULL))
);
CREATE INDEX ix_payroll_period_dates ON payroll_periods(tenant_id,company_id,period_start,period_end);
CREATE TABLE employee_attendance(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,payroll_period_id uuid NOT NULL,
 employee_id uuid NOT NULL,contract_id uuid NOT NULL,worked_days numeric(6,2) NOT NULL,paid_leave_days numeric(6,2) NOT NULL DEFAULT 0,
 unpaid_leave_days numeric(6,2) NOT NULL DEFAULT 0,worked_hours numeric(8,2) NOT NULL DEFAULT 0,overtime_hours numeric(8,2) NOT NULL DEFAULT 0,
 attendance_status varchar(10) NOT NULL DEFAULT 'DRAFT',created_by uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT now(),approved_by uuid,approved_at timestamptz,
 CONSTRAINT fk_attendance_period FOREIGN KEY(tenant_id,company_id,payroll_period_id) REFERENCES payroll_periods(tenant_id,company_id,id),
 CONSTRAINT fk_attendance_employee FOREIGN KEY(tenant_id,company_id,employee_id) REFERENCES employees(tenant_id,company_id,id),
 CONSTRAINT fk_attendance_contract FOREIGN KEY(tenant_id,company_id,contract_id) REFERENCES employment_contracts(tenant_id,company_id,id),
 CONSTRAINT uq_attendance_id UNIQUE(tenant_id,company_id,id),CONSTRAINT uq_attendance_employee_period UNIQUE(tenant_id,company_id,payroll_period_id,employee_id),
 CONSTRAINT ck_attendance_values CHECK(worked_days>=0 AND paid_leave_days>=0 AND unpaid_leave_days>=0 AND worked_hours>=0 AND overtime_hours>=0 AND worked_days+paid_leave_days+unpaid_leave_days<=31 AND worked_hours<=744 AND overtime_hours<=200),
 CONSTRAINT ck_attendance_status CHECK((attendance_status='DRAFT' AND approved_by IS NULL AND approved_at IS NULL) OR (attendance_status='APPROVED' AND approved_by IS NOT NULL AND approved_at IS NOT NULL))
);
CREATE INDEX ix_attendance_period ON employee_attendance(tenant_id,company_id,payroll_period_id,attendance_status);
CREATE TABLE payroll_statutory_rules(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,jurisdiction_code varchar(12) NOT NULL,
 rule_code varchar(50) NOT NULL,rule_name varchar(120) NOT NULL,rule_type varchar(28) NOT NULL,calculation_method varchar(12) NOT NULL,
 rate_percent numeric(12,8) NOT NULL DEFAULT 0,fixed_amount numeric(28,8) NOT NULL DEFAULT 0,base_floor numeric(28,8) NOT NULL DEFAULT 0,
 base_ceiling numeric(28,8),effective_from date NOT NULL,effective_to date,is_active boolean NOT NULL DEFAULT true,created_by uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_payroll_rule_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT uq_payroll_rule_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_payroll_rule_version UNIQUE(tenant_id,company_id,jurisdiction_code,rule_code,effective_from),
 CONSTRAINT ck_payroll_rule_type CHECK(rule_type IN('EMPLOYEE_DEDUCTION','EMPLOYER_CONTRIBUTION','INCOME_TAX','OVERTIME_MULTIPLIER')),
 CONSTRAINT ck_payroll_rule_method CHECK(calculation_method IN('PERCENTAGE','FIXED','BRACKET')),
 CONSTRAINT ck_payroll_rule_values CHECK(rate_percent BETWEEN 0 AND 100 AND fixed_amount>=0 AND base_floor>=0 AND (base_ceiling IS NULL OR base_ceiling>=base_floor)),
 CONSTRAINT ck_payroll_rule_dates CHECK(effective_to IS NULL OR effective_to>=effective_from)
);
CREATE TABLE payroll_tax_brackets(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,jurisdiction_code varchar(12) NOT NULL,
 lower_bound numeric(28,8) NOT NULL,upper_bound numeric(28,8),rate_percent numeric(12,8) NOT NULL,fixed_offset numeric(28,8) NOT NULL DEFAULT 0,
 effective_from date NOT NULL,effective_to date,is_active boolean NOT NULL DEFAULT true,created_by uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_payroll_tax_bracket_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT uq_payroll_tax_bracket_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT ck_payroll_tax_bracket_values CHECK(lower_bound>=0 AND (upper_bound IS NULL OR upper_bound>lower_bound) AND rate_percent BETWEEN 0 AND 100 AND fixed_offset>=0),
 CONSTRAINT ck_payroll_tax_bracket_dates CHECK(effective_to IS NULL OR effective_to>=effective_from)
);
CREATE INDEX ix_payroll_rules_effective ON payroll_statutory_rules(tenant_id,company_id,jurisdiction_code,rule_code,effective_from,effective_to);
CREATE INDEX ix_payroll_tax_brackets_effective ON payroll_tax_brackets(tenant_id,company_id,jurisdiction_code,effective_from,lower_bound);
ALTER TABLE payroll_periods ENABLE ROW LEVEL SECURITY;ALTER TABLE employee_attendance ENABLE ROW LEVEL SECURITY;
ALTER TABLE payroll_statutory_rules ENABLE ROW LEVEL SECURITY;ALTER TABLE payroll_tax_brackets ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_payroll_periods ON payroll_periods USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
CREATE POLICY tenant_employee_attendance ON employee_attendance USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
CREATE POLICY tenant_payroll_statutory_rules ON payroll_statutory_rules USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
CREATE POLICY tenant_payroll_tax_brackets ON payroll_tax_brackets USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);

CREATE OR REPLACE FUNCTION guard_payroll_period_lifecycle() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP='INSERT' THEN
  IF NEW.period_status<>'OPEN' OR NEW.closed_by IS NOT NULL OR NEW.closed_at IS NOT NULL OR NOT EXISTS(SELECT 1 FROM fiscal_periods f WHERE f.tenant_id=NEW.tenant_id AND f.company_id=NEW.company_id AND f.id=NEW.fiscal_period_id AND f.period_status='OPEN' AND NEW.period_start>=f.starts_on AND NEW.period_end<=f.ends_on) THEN RAISE EXCEPTION 'Payroll period must start OPEN within an open fiscal period'; END IF;RETURN NEW;
 END IF;
 IF TG_OP='DELETE' THEN IF OLD.period_status<>'OPEN' OR EXISTS(SELECT 1 FROM employee_attendance a WHERE a.tenant_id=OLD.tenant_id AND a.company_id=OLD.company_id AND a.payroll_period_id=OLD.id) THEN RAISE EXCEPTION 'Payroll period with attendance or closed status cannot be deleted'; END IF;RETURN OLD;END IF;
 IF OLD.period_status='OPEN' AND NEW.period_status='CLOSED' THEN
  IF NEW.closed_by IS NULL OR NEW.closed_at IS NULL OR (NEW.tenant_id,NEW.company_id,NEW.id,NEW.period_code,NEW.fiscal_period_id,NEW.period_start,NEW.period_end,NEW.payment_date,NEW.created_by,NEW.created_at) IS DISTINCT FROM (OLD.tenant_id,OLD.company_id,OLD.id,OLD.period_code,OLD.fiscal_period_id,OLD.period_start,OLD.period_end,OLD.payment_date,OLD.created_by,OLD.created_at) THEN RAISE EXCEPTION 'Invalid payroll period close';END IF;RETURN NEW;
 END IF;RAISE EXCEPTION 'Invalid payroll period transition';
END $$;
CREATE TRIGGER trg_payroll_period_lifecycle BEFORE INSERT OR UPDATE OR DELETE ON payroll_periods FOR EACH ROW EXECUTE FUNCTION guard_payroll_period_lifecycle();

CREATE OR REPLACE FUNCTION guard_employee_attendance_lifecycle() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE scheduled_days numeric(6,2);
BEGIN
 IF TG_OP='INSERT' THEN
  IF NEW.attendance_status<>'DRAFT' OR NEW.approved_by IS NOT NULL OR NEW.approved_at IS NOT NULL THEN RAISE EXCEPTION 'Attendance must start DRAFT';END IF;
  IF NOT EXISTS(SELECT 1 FROM payroll_periods p JOIN employment_contracts c ON c.tenant_id=p.tenant_id AND c.company_id=p.company_id JOIN employees e ON e.tenant_id=c.tenant_id AND e.company_id=c.company_id AND e.id=c.employee_id WHERE p.tenant_id=NEW.tenant_id AND p.company_id=NEW.company_id AND p.id=NEW.payroll_period_id AND p.period_status='OPEN' AND c.id=NEW.contract_id AND c.employee_id=NEW.employee_id AND c.contract_status='ACTIVE' AND e.employee_status='ACTIVE' AND c.start_date<=p.period_end AND (c.end_date IS NULL OR c.end_date>=p.period_start)) THEN RAISE EXCEPTION 'Attendance must match active employee, contract and period';END IF;
  SELECT work_days_per_month INTO scheduled_days FROM employment_contracts WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id AND id=NEW.contract_id;
  IF NEW.worked_days+NEW.paid_leave_days+NEW.unpaid_leave_days>scheduled_days THEN RAISE EXCEPTION 'Attendance days exceed contract schedule';END IF;RETURN NEW;
 END IF;
 IF TG_OP='DELETE' THEN IF OLD.attendance_status<>'DRAFT' THEN RAISE EXCEPTION 'Approved attendance cannot be deleted';END IF;RETURN OLD;END IF;
 IF OLD.attendance_status='DRAFT' AND NEW.attendance_status='APPROVED' THEN
  IF NEW.approved_by IS NULL OR NEW.approved_at IS NULL OR (NEW.tenant_id,NEW.company_id,NEW.id,NEW.payroll_period_id,NEW.employee_id,NEW.contract_id,NEW.worked_days,NEW.paid_leave_days,NEW.unpaid_leave_days,NEW.worked_hours,NEW.overtime_hours,NEW.created_by,NEW.created_at) IS DISTINCT FROM (OLD.tenant_id,OLD.company_id,OLD.id,OLD.payroll_period_id,OLD.employee_id,OLD.contract_id,OLD.worked_days,OLD.paid_leave_days,OLD.unpaid_leave_days,OLD.worked_hours,OLD.overtime_hours,OLD.created_by,OLD.created_at) THEN RAISE EXCEPTION 'Approved attendance values are immutable';END IF;
  IF NOT EXISTS(SELECT 1 FROM payroll_periods p JOIN employment_contracts c ON c.tenant_id=p.tenant_id AND c.company_id=p.company_id JOIN employees e ON e.tenant_id=c.tenant_id AND e.company_id=c.company_id AND e.id=c.employee_id WHERE p.tenant_id=NEW.tenant_id AND p.company_id=NEW.company_id AND p.id=NEW.payroll_period_id AND p.period_status='OPEN' AND c.id=NEW.contract_id AND c.employee_id=NEW.employee_id AND c.contract_status='ACTIVE' AND e.employee_status='ACTIVE') THEN RAISE EXCEPTION 'Attendance period or contract is no longer active';END IF;RETURN NEW;
 ELSIF OLD.attendance_status='DRAFT' AND NEW.attendance_status='DRAFT' THEN RETURN NEW;END IF;RAISE EXCEPTION 'Invalid attendance transition';
END $$;
CREATE TRIGGER trg_employee_attendance_lifecycle BEFORE INSERT OR UPDATE OR DELETE ON employee_attendance FOR EACH ROW EXECUTE FUNCTION guard_employee_attendance_lifecycle();

CREATE OR REPLACE FUNCTION guard_payroll_statutory_rule_append_only() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'Statutory rule versions are immutable; create a new effective-dated version';END $$;
CREATE TRIGGER trg_payroll_statutory_rule_append_only BEFORE UPDATE OR DELETE ON payroll_statutory_rules FOR EACH ROW EXECUTE FUNCTION guard_payroll_statutory_rule_append_only();
CREATE OR REPLACE FUNCTION guard_payroll_tax_bracket_append_only() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'Tax bracket versions are immutable; create a new effective-dated version';END $$;
CREATE TRIGGER trg_payroll_tax_bracket_append_only BEFORE UPDATE OR DELETE ON payroll_tax_brackets FOR EACH ROW EXECUTE FUNCTION guard_payroll_tax_bracket_append_only();
COMMIT;
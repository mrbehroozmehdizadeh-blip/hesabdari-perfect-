BEGIN;

CREATE TABLE payroll_runs(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL, payroll_period_id uuid NOT NULL,
 run_number integer NOT NULL, calculation_version varchar(30) NOT NULL,
 run_status varchar(10) NOT NULL DEFAULT 'DRAFT',
 currency_code varchar(3) NOT NULL,
 employee_count integer NOT NULL DEFAULT 0,
 gross_total numeric(28,8) NOT NULL DEFAULT 0,
 employee_deductions_total numeric(28,8) NOT NULL DEFAULT 0,
 income_tax_total numeric(28,8) NOT NULL DEFAULT 0,
 employer_contributions_total numeric(28,8) NOT NULL DEFAULT 0,
 net_payable_total numeric(28,8) NOT NULL DEFAULT 0,
 created_by uuid NOT NULL, created_at timestamptz NOT NULL DEFAULT now(),
 approved_by uuid, approved_at timestamptz,
 cancelled_by uuid, cancelled_at timestamptz, cancellation_reason varchar(500),
 CONSTRAINT fk_payroll_run_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT fk_payroll_run_period FOREIGN KEY(tenant_id,company_id,payroll_period_id) REFERENCES payroll_periods(tenant_id,company_id,id),
 CONSTRAINT uq_payroll_run_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_payroll_run_number UNIQUE(tenant_id,company_id,payroll_period_id,run_number),
 CONSTRAINT ck_payroll_run_number CHECK(run_number>0),
 CONSTRAINT ck_payroll_run_totals CHECK(employee_count>=0 AND gross_total>=0 AND employee_deductions_total>=0 AND income_tax_total>=0 AND employer_contributions_total>=0 AND net_payable_total>=0),
 CONSTRAINT ck_payroll_run_status CHECK(
  (run_status='DRAFT' AND approved_by IS NULL AND approved_at IS NULL AND cancelled_by IS NULL AND cancelled_at IS NULL AND cancellation_reason IS NULL) OR
  (run_status='APPROVED' AND approved_by IS NOT NULL AND approved_at IS NOT NULL AND cancelled_by IS NULL AND cancelled_at IS NULL AND cancellation_reason IS NULL) OR
  (run_status='CANCELLED' AND cancelled_by IS NOT NULL AND cancelled_at IS NOT NULL AND length(trim(cancellation_reason))>0)
 )
);
CREATE INDEX ix_payroll_runs_period ON payroll_runs(tenant_id,company_id,payroll_period_id,run_status,run_number DESC);
ALTER TABLE payroll_runs ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_payroll_runs ON payroll_runs USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);

CREATE TABLE payroll_run_lines(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL, payroll_run_id uuid NOT NULL,
 employee_id uuid NOT NULL, contract_id uuid NOT NULL, attendance_id uuid NOT NULL,
 employee_number_snapshot varchar(40) NOT NULL,
 employee_name_snapshot varchar(201) NOT NULL,
 contract_number_snapshot varchar(60) NOT NULL,
 currency_code varchar(3) NOT NULL,
 base_pay numeric(28,8) NOT NULL DEFAULT 0,
 earnings_total numeric(28,8) NOT NULL DEFAULT 0,
 overtime_pay numeric(28,8) NOT NULL DEFAULT 0,
 gross_pay numeric(28,8) NOT NULL DEFAULT 0,
 employee_deductions numeric(28,8) NOT NULL DEFAULT 0,
 income_tax numeric(28,8) NOT NULL DEFAULT 0,
 employer_contributions numeric(28,8) NOT NULL DEFAULT 0,
 net_pay numeric(28,8) NOT NULL DEFAULT 0,
 calculation_details jsonb NOT NULL DEFAULT '{}'::jsonb,
 created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_payroll_line_run FOREIGN KEY(tenant_id,company_id,payroll_run_id) REFERENCES payroll_runs(tenant_id,company_id,id),
 CONSTRAINT fk_payroll_line_employee FOREIGN KEY(tenant_id,company_id,employee_id) REFERENCES employees(tenant_id,company_id,id),
 CONSTRAINT fk_payroll_line_contract FOREIGN KEY(tenant_id,company_id,contract_id) REFERENCES employment_contracts(tenant_id,company_id,id),
 CONSTRAINT fk_payroll_line_attendance FOREIGN KEY(tenant_id,company_id,attendance_id) REFERENCES employee_attendance(tenant_id,company_id,id),
 CONSTRAINT uq_payroll_line_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_payroll_line_employee UNIQUE(tenant_id,company_id,payroll_run_id,employee_id),
 CONSTRAINT ck_payroll_line_amounts CHECK(base_pay>=0 AND earnings_total>=0 AND overtime_pay>=0 AND gross_pay>=0 AND employee_deductions>=0 AND income_tax>=0 AND employer_contributions>=0 AND net_pay>=0),
 CONSTRAINT ck_payroll_line_arithmetic CHECK(gross_pay=base_pay+earnings_total+overtime_pay AND net_pay=gross_pay-employee_deductions-income_tax),
 CONSTRAINT ck_payroll_line_snapshot CHECK(length(trim(employee_number_snapshot))>0 AND length(trim(employee_name_snapshot))>0 AND length(trim(contract_number_snapshot))>0),
 CONSTRAINT ck_payroll_line_details CHECK(jsonb_typeof(calculation_details)='object')
);
CREATE INDEX ix_payroll_run_lines_employee ON payroll_run_lines(tenant_id,company_id,employee_id,payroll_run_id);
ALTER TABLE payroll_run_lines ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_payroll_run_lines ON payroll_run_lines USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);

CREATE OR REPLACE FUNCTION guard_payroll_run_line_lifecycle()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE run_status text;
BEGIN
 IF TG_OP='UPDATE' OR TG_OP='DELETE' THEN
  SELECT r.run_status INTO run_status FROM payroll_runs r
   WHERE r.tenant_id=OLD.tenant_id AND r.company_id=OLD.company_id AND r.id=OLD.payroll_run_id FOR UPDATE;
  IF run_status IS DISTINCT FROM 'DRAFT' THEN RAISE EXCEPTION 'Payroll run lines are immutable after approval or cancellation'; END IF;
  IF TG_OP='DELETE' THEN RETURN OLD; END IF;
 END IF;
 IF TG_OP='INSERT' THEN
  SELECT r.run_status INTO run_status FROM payroll_runs r
   WHERE r.tenant_id=NEW.tenant_id AND r.company_id=NEW.company_id AND r.id=NEW.payroll_run_id FOR UPDATE;
  IF run_status IS DISTINCT FROM 'DRAFT' THEN RAISE EXCEPTION 'Payroll lines can only be added to a draft run'; END IF;
  IF NOT EXISTS(
   SELECT 1 FROM payroll_runs r
   JOIN employee_attendance a ON a.tenant_id=r.tenant_id AND a.company_id=r.company_id AND a.id=NEW.attendance_id
   JOIN employment_contracts c ON c.tenant_id=a.tenant_id AND c.company_id=a.company_id AND c.id=a.contract_id
   WHERE r.tenant_id=NEW.tenant_id AND r.company_id=NEW.company_id AND r.id=NEW.payroll_run_id
    AND r.payroll_period_id=a.payroll_period_id AND a.employee_id=NEW.employee_id AND a.contract_id=NEW.contract_id
    AND a.attendance_status='APPROVED' AND c.currency_code=NEW.currency_code
  ) THEN RAISE EXCEPTION 'Payroll line must match approved attendance, contract, period and currency'; END IF;
  RETURN NEW;
 END IF;
 IF (NEW.tenant_id,NEW.company_id,NEW.id,NEW.payroll_run_id,NEW.employee_id,NEW.contract_id,NEW.attendance_id,NEW.employee_number_snapshot,NEW.employee_name_snapshot,NEW.contract_number_snapshot,NEW.currency_code,NEW.base_pay,NEW.earnings_total,NEW.overtime_pay,NEW.gross_pay,NEW.employee_deductions,NEW.income_tax,NEW.employer_contributions,NEW.net_pay,NEW.calculation_details,NEW.created_at)
  IS DISTINCT FROM
  (OLD.tenant_id,OLD.company_id,OLD.id,OLD.payroll_run_id,OLD.employee_id,OLD.contract_id,OLD.attendance_id,OLD.employee_number_snapshot,OLD.employee_name_snapshot,OLD.contract_number_snapshot,OLD.currency_code,OLD.base_pay,OLD.earnings_total,OLD.overtime_pay,OLD.gross_pay,OLD.employee_deductions,OLD.income_tax,OLD.employer_contributions,OLD.net_pay,OLD.calculation_details,OLD.created_at)
 THEN RAISE EXCEPTION 'Payroll run line snapshots are immutable'; END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_payroll_run_line_lifecycle BEFORE INSERT OR UPDATE OR DELETE ON payroll_run_lines FOR EACH ROW EXECUTE FUNCTION guard_payroll_run_line_lifecycle();

CREATE OR REPLACE FUNCTION guard_payroll_run_lifecycle()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE line_count integer; gross numeric(28,8); deductions numeric(28,8); taxes numeric(28,8); employer numeric(28,8); net numeric(28,8);
BEGIN
 IF TG_OP='INSERT' THEN
  IF NEW.run_status<>'DRAFT' OR NEW.approved_by IS NOT NULL OR NEW.approved_at IS NOT NULL OR NEW.cancelled_by IS NOT NULL OR NEW.cancelled_at IS NOT NULL THEN RAISE EXCEPTION 'Payroll run must start as DRAFT'; END IF;
  IF NOT EXISTS(SELECT 1 FROM payroll_periods p WHERE p.tenant_id=NEW.tenant_id AND p.company_id=NEW.company_id AND p.id=NEW.payroll_period_id AND p.period_status='OPEN') THEN RAISE EXCEPTION 'Payroll run requires an open payroll period'; END IF;
  RETURN NEW;
 END IF;
 IF TG_OP='DELETE' THEN
  IF OLD.run_status<>'DRAFT' OR EXISTS(SELECT 1 FROM payroll_run_lines l WHERE l.tenant_id=OLD.tenant_id AND l.company_id=OLD.company_id AND l.payroll_run_id=OLD.id) THEN RAISE EXCEPTION 'Only empty draft payroll runs can be deleted'; END IF;
  RETURN OLD;
 END IF;
 IF OLD.run_status='DRAFT' AND NEW.run_status='DRAFT' THEN
  IF (NEW.tenant_id,NEW.company_id,NEW.id,NEW.payroll_period_id,NEW.run_number,NEW.calculation_version,NEW.currency_code,NEW.created_by,NEW.created_at) IS DISTINCT FROM (OLD.tenant_id,OLD.company_id,OLD.id,OLD.payroll_period_id,OLD.run_number,OLD.calculation_version,OLD.currency_code,OLD.created_by,OLD.created_at) THEN RAISE EXCEPTION 'Payroll run identity is immutable'; END IF;
  RETURN NEW;
 END IF;
 IF OLD.run_status='DRAFT' AND NEW.run_status='APPROVED' THEN
  IF NEW.approved_by IS NULL OR NEW.approved_at IS NULL OR NEW.approved_by=OLD.created_by OR
   (NEW.tenant_id,NEW.company_id,NEW.id,NEW.payroll_period_id,NEW.run_number,NEW.calculation_version,NEW.currency_code,NEW.created_by,NEW.created_at,NEW.cancelled_by,NEW.cancelled_at,NEW.cancellation_reason)
   IS DISTINCT FROM
   (OLD.tenant_id,OLD.company_id,OLD.id,OLD.payroll_period_id,OLD.run_number,OLD.calculation_version,OLD.currency_code,OLD.created_by,OLD.created_at,OLD.cancelled_by,OLD.cancelled_at,OLD.cancellation_reason)
  THEN RAISE EXCEPTION 'Payroll approval requires a different approver and immutable run identity'; END IF;
  SELECT count(*),coalesce(sum(gross_pay),0),coalesce(sum(employee_deductions),0),coalesce(sum(income_tax),0),coalesce(sum(employer_contributions),0),coalesce(sum(net_pay),0)
   INTO line_count,gross,deductions,taxes,employer,net FROM payroll_run_lines WHERE tenant_id=OLD.tenant_id AND company_id=OLD.company_id AND payroll_run_id=OLD.id;
  IF line_count=0 OR NEW.employee_count<>line_count OR NEW.gross_total<>gross OR NEW.employee_deductions_total<>deductions OR NEW.income_tax_total<>taxes OR NEW.employer_contributions_total<>employer OR NEW.net_payable_total<>net THEN RAISE EXCEPTION 'Payroll run totals must exactly reconcile to immutable payroll lines'; END IF;
  IF EXISTS(SELECT 1 FROM payroll_periods p WHERE p.tenant_id=OLD.tenant_id AND p.company_id=OLD.company_id AND p.id=OLD.payroll_period_id AND p.period_status<>'OPEN') THEN RAISE EXCEPTION 'Payroll period must remain open during approval'; END IF;
  RETURN NEW;
 END IF;
 IF OLD.run_status='DRAFT' AND NEW.run_status='CANCELLED' THEN
  IF NEW.cancelled_by IS NULL OR NEW.cancelled_at IS NULL OR length(trim(coalesce(NEW.cancellation_reason,'')))=0 OR
   (NEW.tenant_id,NEW.company_id,NEW.id,NEW.payroll_period_id,NEW.run_number,NEW.calculation_version,NEW.currency_code,NEW.created_by,NEW.created_at,NEW.approved_by,NEW.approved_at)
   IS DISTINCT FROM
   (OLD.tenant_id,OLD.company_id,OLD.id,OLD.payroll_period_id,OLD.run_number,OLD.calculation_version,OLD.currency_code,OLD.created_by,OLD.created_at,OLD.approved_by,OLD.approved_at)
  THEN RAISE EXCEPTION 'Payroll cancellation metadata is required and run identity is immutable'; END IF;
  RETURN NEW;
 END IF;
 RAISE EXCEPTION 'Invalid payroll run transition';
END $$;
CREATE TRIGGER trg_payroll_run_lifecycle BEFORE INSERT OR UPDATE OR DELETE ON payroll_runs FOR EACH ROW EXECUTE FUNCTION guard_payroll_run_lifecycle();

COMMIT;

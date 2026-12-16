BEGIN;
CREATE TABLE payroll_runs(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,payroll_period_id uuid NOT NULL,
 run_number varchar(60) NOT NULL,jurisdiction_code varchar(12) NOT NULL,idempotency_key uuid NOT NULL,
 run_status varchar(12) NOT NULL DEFAULT 'CALCULATED',currency_code varchar(3) NOT NULL,
 gross_earnings numeric(28,8) NOT NULL,employee_deductions numeric(28,8) NOT NULL,income_tax numeric(28,8) NOT NULL,
 employer_contributions numeric(28,8) NOT NULL,net_pay numeric(28,8) NOT NULL,employee_count integer NOT NULL,
 created_by uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_payroll_run_period FOREIGN KEY(tenant_id,company_id,payroll_period_id) REFERENCES payroll_periods(tenant_id,company_id,id),
 CONSTRAINT uq_payroll_run_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_payroll_run_period UNIQUE(tenant_id,company_id,payroll_period_id),
 CONSTRAINT uq_payroll_run_number UNIQUE(tenant_id,company_id,run_number),
 CONSTRAINT uq_payroll_run_idempotency UNIQUE(tenant_id,company_id,idempotency_key),
 CONSTRAINT ck_payroll_run_status CHECK(run_status IN('CALCULATED','APPROVED','POSTED')),
 CONSTRAINT ck_payroll_run_totals CHECK(gross_earnings>=0 AND employee_deductions>=0 AND income_tax>=0 AND employer_contributions>=0 AND net_pay>=0 AND employee_count>0)
);
CREATE TABLE payroll_run_employee_results(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,payroll_run_id uuid NOT NULL,
 employee_id uuid NOT NULL,contract_id uuid NOT NULL,attendance_id uuid NOT NULL,employee_number varchar(40) NOT NULL,
 employee_name varchar(201) NOT NULL,cost_center_id uuid NOT NULL,currency_code varchar(3) NOT NULL,salary_basis varchar(10) NOT NULL,
 base_pay numeric(28,8) NOT NULL,earnings_total numeric(28,8) NOT NULL,employee_deductions numeric(28,8) NOT NULL,
 income_tax numeric(28,8) NOT NULL,employer_contributions numeric(28,8) NOT NULL,net_pay numeric(28,8) NOT NULL,
 taxable_base numeric(28,8) NOT NULL,insurable_base numeric(28,8) NOT NULL,created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_payroll_result_run FOREIGN KEY(tenant_id,company_id,payroll_run_id) REFERENCES payroll_runs(tenant_id,company_id,id),
 CONSTRAINT fk_payroll_result_employee FOREIGN KEY(tenant_id,company_id,employee_id) REFERENCES employees(tenant_id,company_id,id),
 CONSTRAINT fk_payroll_result_contract FOREIGN KEY(tenant_id,company_id,contract_id) REFERENCES employment_contracts(tenant_id,company_id,id),
 CONSTRAINT fk_payroll_result_attendance FOREIGN KEY(tenant_id,company_id,attendance_id) REFERENCES employee_attendance(tenant_id,company_id,id),
 CONSTRAINT fk_payroll_result_center FOREIGN KEY(tenant_id,company_id,cost_center_id) REFERENCES cost_centers(tenant_id,company_id,id),
 CONSTRAINT uq_payroll_result_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_payroll_result_employee UNIQUE(tenant_id,company_id,payroll_run_id,employee_id),
 CONSTRAINT ck_payroll_result_values CHECK(base_pay>=0 AND earnings_total>=0 AND employee_deductions>=0 AND income_tax>=0 AND employer_contributions>=0 AND net_pay>=0 AND taxable_base>=0 AND insurable_base>=0 AND salary_basis IN('MONTHLY','DAILY','HOURLY'))
);
CREATE TABLE payroll_run_lines(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),tenant_id uuid NOT NULL,company_id uuid NOT NULL,payroll_run_id uuid NOT NULL,
 employee_result_id uuid NOT NULL,line_number integer NOT NULL,line_code varchar(60) NOT NULL,line_name varchar(160) NOT NULL,
 line_type varchar(28) NOT NULL,calculation_method varchar(24) NOT NULL,source_component_id uuid,source_rule_id uuid,
 calculation_base numeric(28,8) NOT NULL DEFAULT 0,rate_percent numeric(12,8) NOT NULL DEFAULT 0,
 quantity numeric(28,8) NOT NULL DEFAULT 0,amount numeric(28,8) NOT NULL,is_taxable boolean NOT NULL DEFAULT false,is_insurable boolean NOT NULL DEFAULT false,
 CONSTRAINT fk_payroll_line_run FOREIGN KEY(tenant_id,company_id,payroll_run_id) REFERENCES payroll_runs(tenant_id,company_id,id),
 CONSTRAINT fk_payroll_line_result FOREIGN KEY(tenant_id,company_id,employee_result_id) REFERENCES payroll_run_employee_results(tenant_id,company_id,id),
 CONSTRAINT fk_payroll_line_component FOREIGN KEY(tenant_id,company_id,source_component_id) REFERENCES payroll_components(tenant_id,company_id,id),
 CONSTRAINT fk_payroll_line_rule FOREIGN KEY(tenant_id,company_id,source_rule_id) REFERENCES payroll_statutory_rules(tenant_id,company_id,id),
 CONSTRAINT uq_payroll_line_number UNIQUE(tenant_id,company_id,employee_result_id,line_number),
 CONSTRAINT ck_payroll_line_type CHECK(line_type IN('BASE_EARNING','EARNING','DEDUCTION','INCOME_TAX','EMPLOYER_CONTRIBUTION','OVERTIME')),
 CONSTRAINT ck_payroll_line_values CHECK(calculation_base>=0 AND rate_percent>=0 AND quantity>=0 AND amount>=0)
);
CREATE INDEX ix_payroll_runs_period ON payroll_runs(tenant_id,company_id,payroll_period_id,created_at DESC);
CREATE INDEX ix_payroll_results_run ON payroll_run_employee_results(tenant_id,company_id,payroll_run_id,employee_number);
CREATE INDEX ix_payroll_lines_result ON payroll_run_lines(tenant_id,company_id,employee_result_id,line_number);
ALTER TABLE payroll_runs ENABLE ROW LEVEL SECURITY;
ALTER TABLE payroll_run_employee_results ENABLE ROW LEVEL SECURITY;
ALTER TABLE payroll_run_lines ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_payroll_runs ON payroll_runs USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
CREATE POLICY tenant_payroll_run_results ON payroll_run_employee_results USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
CREATE POLICY tenant_payroll_run_lines ON payroll_run_lines USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid) WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
CREATE OR REPLACE FUNCTION reject_payroll_calculation_mutation() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN RAISE EXCEPTION 'Calculated payroll snapshots are immutable; use a controlled adjustment run'; END $$;
CREATE TRIGGER trg_payroll_runs_immutable BEFORE UPDATE OR DELETE ON payroll_runs FOR EACH ROW EXECUTE FUNCTION reject_payroll_calculation_mutation();
CREATE TRIGGER trg_payroll_results_immutable BEFORE UPDATE OR DELETE ON payroll_run_employee_results FOR EACH ROW EXECUTE FUNCTION reject_payroll_calculation_mutation();
CREATE TRIGGER trg_payroll_lines_immutable BEFORE UPDATE OR DELETE ON payroll_run_lines FOR EACH ROW EXECUTE FUNCTION reject_payroll_calculation_mutation();
COMMIT;
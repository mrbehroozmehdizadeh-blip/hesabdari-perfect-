-- Effective-dated, jurisdiction-specific payroll tax and social-insurance rule configuration.
-- No statutory rates are seeded: rates must be supplied and approved for the applicable jurisdiction/year.
BEGIN;

INSERT INTO authorization_permissions(permission_code,description) VALUES
 ('PAYROLL_STATUTORY_READ','مشاهده نسخه‌های مقررات مالیات و بیمه حقوق'),
 ('PAYROLL_STATUTORY_MANAGE','تعریف و انتشار نسخه‌های مقررات مالیات و بیمه حقوق')
ON CONFLICT(permission_code) DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code)
 SELECT 'FINANCE_ADMIN',permission_code FROM authorization_permissions
 WHERE permission_code IN('PAYROLL_STATUTORY_READ','PAYROLL_STATUTORY_MANAGE')
ON CONFLICT DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code) VALUES
 ('FINANCE_ACCOUNTANT','PAYROLL_STATUTORY_READ'),
 ('FINANCE_ACCOUNTANT','PAYROLL_STATUTORY_MANAGE')
ON CONFLICT DO NOTHING;

CREATE TABLE payroll_statutory_schedules(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL,
 jurisdiction_code varchar(12) NOT NULL,
 schedule_code varchar(60) NOT NULL,
 schedule_name varchar(180) NOT NULL,
 tax_year integer NOT NULL,
 effective_from date NOT NULL, effective_to date,
 currency_code varchar(3) NOT NULL,
 schedule_status varchar(12) NOT NULL DEFAULT 'DRAFT',
 version_number integer NOT NULL DEFAULT 1,
 created_by uuid NOT NULL, created_at timestamptz NOT NULL DEFAULT now(),
 published_by uuid, published_at timestamptz,
 CONSTRAINT fk_payroll_statutory_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT uq_payroll_statutory_schedule_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_payroll_statutory_schedule_code UNIQUE(tenant_id,company_id,jurisdiction_code,schedule_code),
 CONSTRAINT ck_payroll_statutory_jurisdiction CHECK(jurisdiction_code ~ '^[A-Z0-9-]{2,12}$'),
 CONSTRAINT ck_payroll_statutory_year CHECK(tax_year BETWEEN 1900 AND 2200),
 CONSTRAINT ck_payroll_statutory_dates CHECK(effective_to IS NULL OR effective_to>=effective_from),
 CONSTRAINT ck_payroll_statutory_currency CHECK(currency_code ~ '^[A-Z]{3}$'),
 CONSTRAINT ck_payroll_statutory_version CHECK(version_number>0),
 CONSTRAINT ck_payroll_statutory_status CHECK(schedule_status IN('DRAFT','PUBLISHED','RETIRED')),
 CONSTRAINT ck_payroll_statutory_publish_metadata CHECK(
  (schedule_status='DRAFT' AND published_by IS NULL AND published_at IS NULL) OR
  (schedule_status IN('PUBLISHED','RETIRED') AND published_by IS NOT NULL AND published_at IS NOT NULL)
 )
);
CREATE INDEX ix_payroll_statutory_schedule_lookup
 ON payroll_statutory_schedules(tenant_id,company_id,jurisdiction_code,effective_from,effective_to);

CREATE TABLE payroll_statutory_rules(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL, schedule_id uuid NOT NULL,
 rule_code varchar(60) NOT NULL, rule_name varchar(180) NOT NULL,
 rule_type varchar(24) NOT NULL,
 calculation_method varchar(16) NOT NULL,
 calculation_basis varchar(24) NOT NULL,
 employee_rate numeric(12,8) NOT NULL DEFAULT 0,
 employer_rate numeric(12,8) NOT NULL DEFAULT 0,
 employee_fixed_amount numeric(28,8) NOT NULL DEFAULT 0,
 employer_fixed_amount numeric(28,8) NOT NULL DEFAULT 0,
 lower_threshold numeric(28,8) NOT NULL DEFAULT 0,
 upper_threshold numeric(28,8),
 annual_cap numeric(28,8),
 priority integer NOT NULL DEFAULT 100,
 is_active boolean NOT NULL DEFAULT true,
 created_by uuid NOT NULL, created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_payroll_statutory_rule_schedule FOREIGN KEY(tenant_id,company_id,schedule_id)
  REFERENCES payroll_statutory_schedules(tenant_id,company_id,id),
 CONSTRAINT uq_payroll_statutory_rule_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_payroll_statutory_rule_code UNIQUE(tenant_id,company_id,schedule_id,rule_code),
 CONSTRAINT ck_payroll_statutory_rule_type CHECK(rule_type IN('INCOME_TAX','EMPLOYEE_INSURANCE','EMPLOYER_INSURANCE','OTHER_DEDUCTION')),
 CONSTRAINT ck_payroll_statutory_method CHECK(calculation_method IN('PERCENTAGE','PROGRESSIVE','FIXED')),
 CONSTRAINT ck_payroll_statutory_basis CHECK(calculation_basis IN('TAXABLE_GROSS','INSURABLE_GROSS','BASE_SALARY','NET_PAY')),
 CONSTRAINT ck_payroll_statutory_rates CHECK(employee_rate BETWEEN 0 AND 1 AND employer_rate BETWEEN 0 AND 1),
 CONSTRAINT ck_payroll_statutory_fixed CHECK(employee_fixed_amount>=0 AND employer_fixed_amount>=0),
 CONSTRAINT ck_payroll_statutory_threshold CHECK(lower_threshold>=0 AND (upper_threshold IS NULL OR upper_threshold>lower_threshold)),
 CONSTRAINT ck_payroll_statutory_cap CHECK(annual_cap IS NULL OR annual_cap>0),
 CONSTRAINT ck_payroll_statutory_priority CHECK(priority BETWEEN 1 AND 100000),
 CONSTRAINT ck_payroll_statutory_method_values CHECK(
  (calculation_method='FIXED' AND employee_rate=0 AND employer_rate=0) OR
  (calculation_method IN('PERCENTAGE','PROGRESSIVE') AND employee_fixed_amount=0 AND employer_fixed_amount=0)
 )
);
CREATE INDEX ix_payroll_statutory_rule_schedule
 ON payroll_statutory_rules(tenant_id,company_id,schedule_id,priority,rule_code);

CREATE OR REPLACE FUNCTION guard_payroll_statutory_schedule()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP='DELETE' THEN
  IF OLD.schedule_status<>'DRAFT' THEN RAISE EXCEPTION 'Published statutory schedules cannot be deleted'; END IF;
  RETURN OLD;
 END IF;
 IF TG_OP='INSERT' THEN
  IF NEW.schedule_status<>'DRAFT' OR NEW.published_by IS NOT NULL OR NEW.published_at IS NOT NULL THEN
   RAISE EXCEPTION 'Statutory schedules must start as DRAFT';
  END IF;
  RETURN NEW;
 END IF;
 IF (NEW.tenant_id,NEW.company_id,NEW.jurisdiction_code,NEW.schedule_code,NEW.tax_year,NEW.effective_from,NEW.effective_to,NEW.currency_code,NEW.version_number,NEW.created_by,NEW.created_at)
  IS DISTINCT FROM
    (OLD.tenant_id,OLD.company_id,OLD.jurisdiction_code,OLD.schedule_code,OLD.tax_year,OLD.effective_from,OLD.effective_to,OLD.currency_code,OLD.version_number,OLD.created_by,OLD.created_at)
 THEN RAISE EXCEPTION 'Statutory schedule identity and effective dates are immutable'; END IF;
 IF OLD.schedule_status='DRAFT' AND NEW.schedule_status='DRAFT' THEN RETURN NEW;
 ELSIF OLD.schedule_status='DRAFT' AND NEW.schedule_status='PUBLISHED' THEN
  IF NEW.published_by IS NULL OR NEW.published_at IS NULL THEN RAISE EXCEPTION 'Publication metadata is required'; END IF;
  IF NOT EXISTS(SELECT 1 FROM payroll_statutory_rules r WHERE r.tenant_id=NEW.tenant_id AND r.company_id=NEW.company_id AND r.schedule_id=NEW.id AND r.is_active) THEN
   RAISE EXCEPTION 'A statutory schedule requires at least one active rule before publication';
  END IF;
  PERFORM pg_advisory_xact_lock(hashtextextended(NEW.tenant_id::text||':'||NEW.company_id::text||':'||NEW.jurisdiction_code,0));
  IF EXISTS(
   SELECT 1 FROM payroll_statutory_schedules s
   WHERE s.tenant_id=NEW.tenant_id AND s.company_id=NEW.company_id
    AND s.jurisdiction_code=NEW.jurisdiction_code AND s.schedule_status='PUBLISHED' AND s.id<>NEW.id
    AND daterange(s.effective_from,COALESCE(s.effective_to+1,'infinity'::date),'[)')
      && daterange(NEW.effective_from,COALESCE(NEW.effective_to+1,'infinity'::date),'[)')
  ) THEN RAISE EXCEPTION 'Published statutory schedules cannot overlap for the same jurisdiction'; END IF;
  RETURN NEW;
 ELSIF OLD.schedule_status='PUBLISHED' AND NEW.schedule_status='RETIRED' THEN
  IF NEW.published_by IS DISTINCT FROM OLD.published_by OR NEW.published_at IS DISTINCT FROM OLD.published_at THEN
   RAISE EXCEPTION 'Publication provenance is immutable';
  END IF;
  RETURN NEW;
 END IF;
 RAISE EXCEPTION 'Invalid statutory schedule lifecycle transition';
END $$;
CREATE TRIGGER trg_payroll_statutory_schedule_guard
 BEFORE INSERT OR UPDATE OR DELETE ON payroll_statutory_schedules
 FOR EACH ROW EXECUTE FUNCTION guard_payroll_statutory_schedule();

CREATE OR REPLACE FUNCTION guard_payroll_statutory_rule()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE status varchar(12);
BEGIN
 IF TG_OP='DELETE' THEN
  SELECT schedule_status INTO status FROM payroll_statutory_schedules
   WHERE tenant_id=OLD.tenant_id AND company_id=OLD.company_id AND id=OLD.schedule_id FOR UPDATE;
  IF status<>'DRAFT' THEN RAISE EXCEPTION 'Rules of published statutory schedules are immutable'; END IF;
  RETURN OLD;
 END IF;
 SELECT schedule_status INTO status FROM payroll_statutory_schedules
  WHERE tenant_id=NEW.tenant_id AND company_id=NEW.company_id AND id=NEW.schedule_id FOR UPDATE;
 IF status IS DISTINCT FROM 'DRAFT' THEN RAISE EXCEPTION 'Rules can only be changed while the schedule is DRAFT'; END IF;
 IF TG_OP='UPDATE' AND (NEW.tenant_id,NEW.company_id,NEW.schedule_id,NEW.rule_code,NEW.created_by,NEW.created_at)
  IS DISTINCT FROM (OLD.tenant_id,OLD.company_id,OLD.schedule_id,OLD.rule_code,OLD.created_by,OLD.created_at)
 THEN RAISE EXCEPTION 'Statutory rule identity is immutable'; END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_payroll_statutory_rule_guard
 BEFORE INSERT OR UPDATE OR DELETE ON payroll_statutory_rules
 FOR EACH ROW EXECUTE FUNCTION guard_payroll_statutory_rule();

ALTER TABLE payroll_statutory_schedules ENABLE ROW LEVEL SECURITY;
ALTER TABLE payroll_statutory_schedules FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_payroll_statutory_schedules ON payroll_statutory_schedules
 USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid)
 WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
ALTER TABLE payroll_statutory_rules ENABLE ROW LEVEL SECURITY;
ALTER TABLE payroll_statutory_rules FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_payroll_statutory_rules ON payroll_statutory_rules
 USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid)
 WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid);
GRANT SELECT,INSERT,UPDATE,DELETE ON payroll_statutory_schedules,payroll_statutory_rules TO samaneh_runtime;

COMMIT;

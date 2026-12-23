-- Behavioral coverage for effective-dated payroll statutory rules and tax brackets.
-- All fixtures are isolated in this transaction and rolled back.
BEGIN;

INSERT INTO tenants(id,tenant_code,display_name)
VALUES ('cccccccc-cccc-4ccc-8ccc-cccccccccccc','PAYROLL-RULE-TEST','Payroll statutory rule behavior test');
INSERT INTO companies(id,tenant_id,company_code,legal_name,functional_currency)
VALUES ('cccccccc-cccc-4ccc-8ccc-cccccccc0001','cccccccc-cccc-4ccc-8ccc-cccccccccccc','PAYROLL-RULE-TEST','Payroll statutory rule behavior test','IRR');

DO $$
DECLARE
 tenant uuid := 'cccccccc-cccc-4ccc-8ccc-cccccccccccc';
 company uuid := 'cccccccc-cccc-4ccc-8ccc-cccccccc0001';
 actor uuid := 'cccccccc-cccc-4ccc-8ccc-cccccccc0002';
 rule_id uuid := 'cccccccc-cccc-4ccc-8ccc-cccccccc0003';
 bracket_id uuid := 'cccccccc-cccc-4ccc-8ccc-cccccccc0004';
 rejected boolean;
BEGIN
 INSERT INTO payroll_statutory_rules
  (id,tenant_id,company_id,jurisdiction_code,rule_code,rule_name,rule_type,calculation_method,
   rate_percent,fixed_amount,base_floor,effective_from,effective_to,is_active,created_by)
 VALUES
  (rule_id,tenant,company,'IR','INCOME-TAX','Income tax','INCOME_TAX','PERCENTAGE',
   10,0,0,'2026-01-01','2026-12-31',true,actor);

 -- An active rule with an overlapping effective interval must be rejected.
 rejected := false;
 BEGIN
  INSERT INTO payroll_statutory_rules
   (tenant_id,company_id,jurisdiction_code,rule_code,rule_name,rule_type,calculation_method,
    rate_percent,effective_from,is_active,created_by)
  VALUES(tenant,company,'IR','INCOME-TAX','Income tax duplicate','INCOME_TAX','PERCENTAGE',
         12,'2026-06-01',true,actor);
 EXCEPTION WHEN OTHERS THEN rejected := true;
 END;
 IF NOT rejected THEN RAISE EXCEPTION 'Overlapping active statutory rule version was accepted'; END IF;

 -- Retirement is allowed, but the terms of a published version remain immutable.
 UPDATE payroll_statutory_rules SET is_active=false WHERE id=rule_id;
 IF (SELECT is_active FROM payroll_statutory_rules WHERE id=rule_id) THEN
  RAISE EXCEPTION 'Statutory rule retirement did not persist';
 END IF;
 UPDATE payroll_statutory_rules SET is_active=true WHERE id=rule_id;
 rejected := false;
 BEGIN
  UPDATE payroll_statutory_rules SET rate_percent=11 WHERE id=rule_id;
 EXCEPTION WHEN OTHERS THEN rejected := true;
 END;
 IF NOT rejected THEN RAISE EXCEPTION 'Statutory rule terms were mutable'; END IF;
 rejected := false;
 BEGIN
  DELETE FROM payroll_statutory_rules WHERE id=rule_id;
 EXCEPTION WHEN OTHERS THEN rejected := true;
 END;
 IF NOT rejected THEN RAISE EXCEPTION 'Statutory rule deletion was accepted'; END IF;

 -- A new version may take over the same effective period after retirement.
 UPDATE payroll_statutory_rules SET is_active=false WHERE id=rule_id;
 INSERT INTO payroll_statutory_rules
  (tenant_id,company_id,jurisdiction_code,rule_code,rule_name,rule_type,calculation_method,
   rate_percent,effective_from,effective_to,is_active,created_by)
 VALUES(tenant,company,'IR','INCOME-TAX','Income tax replacement','INCOME_TAX','PERCENTAGE',
        11,'2026-01-01','2026-12-31',true,actor);

 INSERT INTO payroll_tax_brackets
  (id,tenant_id,company_id,jurisdiction_code,lower_bound,upper_bound,rate_percent,
   fixed_offset,effective_from,effective_to,is_active,created_by)
 VALUES(bracket_id,tenant,company,'IR',0,100,10,0,'2026-01-01','2026-12-31',true,actor);

 -- Both amount and effective-date ranges overlap: reject.
 rejected := false;
 BEGIN
  INSERT INTO payroll_tax_brackets
   (tenant_id,company_id,jurisdiction_code,lower_bound,upper_bound,rate_percent,
    effective_from,effective_to,is_active,created_by)
  VALUES(tenant,company,'IR',50,150,15,'2026-06-01','2026-12-31',true,actor);
 EXCEPTION WHEN OTHERS THEN rejected := true;
 END;
 IF NOT rejected THEN RAISE EXCEPTION 'Overlapping tax bracket in amount and date was accepted'; END IF;

 -- Adjacent half-open amount ranges are valid.
 INSERT INTO payroll_tax_brackets
  (tenant_id,company_id,jurisdiction_code,lower_bound,upper_bound,rate_percent,
   effective_from,effective_to,is_active,created_by)
 VALUES(tenant,company,'IR',100,200,15,'2026-01-01','2026-12-31',true,actor);

 -- Same amount range in a non-overlapping effective period is valid.
 INSERT INTO payroll_tax_brackets
  (tenant_id,company_id,jurisdiction_code,lower_bound,upper_bound,rate_percent,
   effective_from,effective_to,is_active,created_by)
 VALUES(tenant,company,'IR',0,100,12,'2027-01-01',NULL,true,actor);

 rejected := false;
 BEGIN
  UPDATE payroll_tax_brackets SET rate_percent=11 WHERE id=bracket_id;
 EXCEPTION WHEN OTHERS THEN rejected := true;
 END;
 IF NOT rejected THEN RAISE EXCEPTION 'Tax bracket terms were mutable'; END IF;
 rejected := false;
 BEGIN
  DELETE FROM payroll_tax_brackets WHERE id=bracket_id;
 EXCEPTION WHEN OTHERS THEN rejected := true;
 END;
 IF NOT rejected THEN RAISE EXCEPTION 'Tax bracket deletion was accepted'; END IF;

 -- A bracket version can also be retired without rewriting its terms.
 UPDATE payroll_tax_brackets SET is_active=false WHERE id=bracket_id;
 IF (SELECT is_active FROM payroll_tax_brackets WHERE id=bracket_id) THEN
  RAISE EXCEPTION 'Tax bracket retirement did not persist';
 END IF;
END $$;

ROLLBACK;

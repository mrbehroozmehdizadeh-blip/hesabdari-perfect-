-- Harden the existing effective-dated payroll statutory rules; do not duplicate the established rule model.
BEGIN;

CREATE OR REPLACE FUNCTION guard_payroll_statutory_rule_integrity()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP='DELETE' THEN
  RAISE EXCEPTION 'Payroll statutory rules are retained for audit; deactivate instead of deleting';
 END IF;
 IF TG_OP='UPDATE' THEN
  IF (NEW.tenant_id,NEW.company_id,NEW.jurisdiction_code,NEW.rule_code,NEW.rule_name,NEW.rule_type,
      NEW.calculation_method,NEW.rate_percent,NEW.fixed_amount,NEW.base_floor,NEW.base_ceiling,
      NEW.effective_from,NEW.effective_to,NEW.created_by,NEW.created_at)
   IS DISTINCT FROM
     (OLD.tenant_id,OLD.company_id,OLD.jurisdiction_code,OLD.rule_code,OLD.rule_name,OLD.rule_type,
      OLD.calculation_method,OLD.rate_percent,OLD.fixed_amount,OLD.base_floor,OLD.base_ceiling,
      OLD.effective_from,OLD.effective_to,OLD.created_by,OLD.created_at)
  THEN
   IF EXISTS(SELECT 1 FROM payroll_run_lines l WHERE l.tenant_id=OLD.tenant_id AND l.company_id=OLD.company_id AND l.source_rule_id=OLD.id) THEN
    RAISE EXCEPTION 'A statutory rule used by a calculated payroll run is immutable';
   END IF;
  END IF;
 END IF;
 IF NEW.is_active THEN
  PERFORM pg_advisory_xact_lock(hashtextextended(NEW.tenant_id::text||':'||NEW.company_id::text||':'||NEW.jurisdiction_code||':'||NEW.rule_code,0));
  IF EXISTS(
   SELECT 1 FROM payroll_statutory_rules r
   WHERE r.tenant_id=NEW.tenant_id AND r.company_id=NEW.company_id
    AND r.jurisdiction_code=NEW.jurisdiction_code AND r.rule_code=NEW.rule_code
    AND r.is_active AND r.id<>NEW.id
    AND daterange(r.effective_from,COALESCE(r.effective_to+1,'infinity'::date),'[)')
      && daterange(NEW.effective_from,COALESCE(NEW.effective_to+1,'infinity'::date),'[)')
  ) THEN RAISE EXCEPTION 'Active statutory rule versions cannot overlap'; END IF;
 END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_payroll_statutory_rule_integrity
 BEFORE INSERT OR UPDATE OR DELETE ON payroll_statutory_rules
 FOR EACH ROW EXECUTE FUNCTION guard_payroll_statutory_rule_integrity();

CREATE OR REPLACE FUNCTION guard_payroll_tax_bracket_integrity()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP='DELETE' THEN
  RAISE EXCEPTION 'Payroll tax brackets are retained for audit; deactivate instead of deleting';
 END IF;
 IF TG_OP='UPDATE' AND
  (NEW.tenant_id,NEW.company_id,NEW.jurisdiction_code,NEW.lower_bound,NEW.upper_bound,NEW.rate_percent,
   NEW.fixed_offset,NEW.effective_from,NEW.effective_to,NEW.created_by,NEW.created_at)
  IS DISTINCT FROM
  (OLD.tenant_id,OLD.company_id,OLD.jurisdiction_code,OLD.lower_bound,OLD.upper_bound,OLD.rate_percent,
   OLD.fixed_offset,OLD.effective_from,OLD.effective_to,OLD.created_by,OLD.created_at)
 THEN RAISE EXCEPTION 'Tax bracket terms are immutable; deactivate and create a corrected version'; END IF;
 IF NEW.is_active THEN
  PERFORM pg_advisory_xact_lock(hashtextextended(NEW.tenant_id::text||':'||NEW.company_id::text||':'||NEW.jurisdiction_code||':TAX_BRACKETS',0));
  IF EXISTS(
   SELECT 1 FROM payroll_tax_brackets b
   WHERE b.tenant_id=NEW.tenant_id AND b.company_id=NEW.company_id
    AND b.jurisdiction_code=NEW.jurisdiction_code AND b.is_active AND b.id<>NEW.id
    AND numrange(b.lower_bound,b.upper_bound,'[)') && numrange(NEW.lower_bound,NEW.upper_bound,'[)')
    AND daterange(b.effective_from,COALESCE(b.effective_to+1,'infinity'::date),'[)')
      && daterange(NEW.effective_from,COALESCE(NEW.effective_to+1,'infinity'::date),'[)')
  ) THEN RAISE EXCEPTION 'Active tax brackets cannot overlap in both base amount and effective date'; END IF;
 END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_payroll_tax_bracket_integrity
 BEFORE INSERT OR UPDATE OR DELETE ON payroll_tax_brackets
 FOR EACH ROW EXECUTE FUNCTION guard_payroll_tax_bracket_integrity();


-- The original payroll migration installed blanket append-only guards. Replace
-- those guards so a version can be retired without ever rewriting its terms.
-- The integrity guards above still prevent changing a rule already used by a run.
CREATE OR REPLACE FUNCTION guard_payroll_statutory_rule_append_only()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP='DELETE' THEN
  RAISE EXCEPTION 'Payroll statutory rules are retained for audit; deactivate instead of deleting';
 END IF;
 IF (NEW.tenant_id,NEW.company_id,NEW.id,NEW.jurisdiction_code,NEW.rule_code,NEW.rule_name,
     NEW.rule_type,NEW.calculation_method,NEW.rate_percent,NEW.fixed_amount,NEW.base_floor,
     NEW.base_ceiling,NEW.effective_from,NEW.effective_to,NEW.created_by,NEW.created_at)
  IS DISTINCT FROM
    (OLD.tenant_id,OLD.company_id,OLD.id,OLD.jurisdiction_code,OLD.rule_code,OLD.rule_name,
     OLD.rule_type,OLD.calculation_method,OLD.rate_percent,OLD.fixed_amount,OLD.base_floor,
     OLD.base_ceiling,OLD.effective_from,OLD.effective_to,OLD.created_by,OLD.created_at)
 THEN
  RAISE EXCEPTION 'Payroll statutory rule terms are immutable; deactivate and create a new version';
 END IF;
 RETURN NEW;
END $$;

CREATE OR REPLACE FUNCTION guard_payroll_tax_bracket_append_only()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP='DELETE' THEN
  RAISE EXCEPTION 'Payroll tax brackets are retained for audit; deactivate instead of deleting';
 END IF;
 IF (NEW.tenant_id,NEW.company_id,NEW.id,NEW.jurisdiction_code,NEW.lower_bound,NEW.upper_bound,
     NEW.rate_percent,NEW.fixed_offset,NEW.effective_from,NEW.effective_to,NEW.created_by,NEW.created_at)
  IS DISTINCT FROM
    (OLD.tenant_id,OLD.company_id,OLD.id,OLD.jurisdiction_code,OLD.lower_bound,OLD.upper_bound,
     OLD.rate_percent,OLD.fixed_offset,OLD.effective_from,OLD.effective_to,OLD.created_by,OLD.created_at)
 THEN
  RAISE EXCEPTION 'Payroll tax bracket terms are immutable; deactivate and create a new version';
 END IF;
 RETURN NEW;
END $$;

ALTER TABLE payroll_statutory_rules FORCE ROW LEVEL SECURITY;
ALTER TABLE payroll_tax_brackets FORCE ROW LEVEL SECURITY;
GRANT SELECT,INSERT,UPDATE,DELETE ON payroll_statutory_rules,payroll_tax_brackets TO samaneh_runtime;

COMMIT;

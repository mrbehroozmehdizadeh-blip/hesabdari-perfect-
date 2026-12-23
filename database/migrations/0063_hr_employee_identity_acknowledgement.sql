-- Link HR employee records to authenticated company members and make acknowledgement employee-owned.
BEGIN;

ALTER TABLE employees ADD COLUMN user_id uuid NULL;
CREATE UNIQUE INDEX uq_employee_company_user
 ON employees(tenant_id,company_id,user_id) WHERE user_id IS NOT NULL;

ALTER TABLE employee_performance_reviews ADD COLUMN acknowledged_by uuid NULL;
ALTER TABLE employee_performance_reviews DROP CONSTRAINT ck_performance_review_lifecycle;
ALTER TABLE employee_performance_reviews ADD CONSTRAINT ck_performance_review_lifecycle CHECK(
 (review_status='DRAFT' AND submitted_by IS NULL AND submitted_at IS NULL AND acknowledged_at IS NULL AND acknowledged_by IS NULL) OR
 (review_status='SUBMITTED' AND submitted_by IS NOT NULL AND submitted_at IS NOT NULL AND acknowledged_at IS NULL AND acknowledged_by IS NULL) OR
 (review_status='ACKNOWLEDGED' AND submitted_by IS NOT NULL AND submitted_at IS NOT NULL AND acknowledged_at IS NOT NULL AND acknowledged_by IS NOT NULL)
);

CREATE OR REPLACE FUNCTION guard_employee_performance_review()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP='INSERT' THEN
  IF NEW.review_status<>'DRAFT' THEN RAISE EXCEPTION 'Performance review must start DRAFT'; END IF;
  IF NOT EXISTS(SELECT 1 FROM employees e WHERE e.tenant_id=NEW.tenant_id AND e.company_id=NEW.company_id AND e.id=NEW.employee_id AND e.employee_status='ACTIVE')
     OR NOT EXISTS(SELECT 1 FROM employees r WHERE r.tenant_id=NEW.tenant_id AND r.company_id=NEW.company_id AND r.id=NEW.reviewer_employee_id AND r.employee_status='ACTIVE') THEN
   RAISE EXCEPTION 'Active employee and independent active reviewer are required';
  END IF;
  RETURN NEW;
 END IF;
 IF TG_OP='DELETE' THEN
  IF OLD.review_status<>'DRAFT' THEN RAISE EXCEPTION 'Submitted performance reviews cannot be deleted'; END IF;
  RETURN OLD;
 END IF;
 IF (NEW.tenant_id,NEW.company_id,NEW.review_code,NEW.employee_id,NEW.reviewer_employee_id,NEW.period_start,NEW.period_end,NEW.created_by,NEW.created_at)
  IS DISTINCT FROM (OLD.tenant_id,OLD.company_id,OLD.review_code,OLD.employee_id,OLD.reviewer_employee_id,OLD.period_start,OLD.period_end,OLD.created_by,OLD.created_at)
 THEN RAISE EXCEPTION 'Performance review identity is immutable'; END IF;
 IF OLD.review_status='DRAFT' AND NEW.review_status='DRAFT' THEN RETURN NEW;
 ELSIF OLD.review_status='DRAFT' AND NEW.review_status='SUBMITTED' THEN
  IF NEW.submitted_by IS NULL OR NEW.submitted_at IS NULL OR NEW.overall_rating IS NULL OR NEW.acknowledged_by IS NOT NULL OR NEW.acknowledged_at IS NOT NULL THEN
   RAISE EXCEPTION 'A rating and submission metadata are required';
  END IF;
 ELSIF OLD.review_status='SUBMITTED' AND NEW.review_status='ACKNOWLEDGED' THEN
  IF NEW.acknowledged_at IS NULL OR NEW.acknowledged_by IS NULL THEN RAISE EXCEPTION 'Employee acknowledgement actor and timestamp are required'; END IF;
  IF NOT EXISTS(SELECT 1 FROM employees e JOIN company_memberships m ON m.tenant_id=e.tenant_id AND m.company_id=e.company_id AND m.user_id=e.user_id AND m.is_active WHERE e.tenant_id=NEW.tenant_id AND e.company_id=NEW.company_id AND e.id=NEW.employee_id AND e.user_id=NEW.acknowledged_by AND e.employee_status='ACTIVE') THEN
   RAISE EXCEPTION 'Only the active employee account linked to this review may acknowledge it';
  END IF;
  IF (NEW.overall_rating,NEW.goals,NEW.strengths,NEW.development_areas,NEW.submitted_by,NEW.submitted_at)
   IS DISTINCT FROM (OLD.overall_rating,OLD.goals,OLD.strengths,OLD.development_areas,OLD.submitted_by,OLD.submitted_at)
  THEN RAISE EXCEPTION 'Submitted performance review content is immutable'; END IF;
 ELSE RAISE EXCEPTION 'Invalid performance review transition'; END IF;
 RETURN NEW;
END $$;

INSERT INTO authorization_permissions(permission_code,description)
 VALUES('HR_PERFORMANCE_ACKNOWLEDGE','ثبت مشاهده و دریافت ارزیابی توسط خود کارمند')
 ON CONFLICT(permission_code) DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code) VALUES
 ('FINANCE_ADMIN','HR_PERFORMANCE_ACKNOWLEDGE'),
 ('FINANCE_ACCOUNTANT','HR_PERFORMANCE_ACKNOWLEDGE'),
 ('FINANCE_VIEWER','HR_PERFORMANCE_ACKNOWLEDGE')
 ON CONFLICT DO NOTHING;

COMMIT;

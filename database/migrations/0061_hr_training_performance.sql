-- Human-capital development: training, certifications and controlled performance reviews.
BEGIN;

INSERT INTO authorization_permissions(permission_code,description) VALUES
 ('HR_DEVELOPMENT_READ','مشاهده آموزش‌ها، گواهی‌ها و ارزیابی عملکرد کارکنان'),
 ('HR_DEVELOPMENT_MANAGE','مدیریت دوره‌های آموزشی و چرخه ارزیابی عملکرد')
ON CONFLICT(permission_code) DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code)
 SELECT 'FINANCE_ADMIN',permission_code FROM authorization_permissions
 WHERE permission_code IN('HR_DEVELOPMENT_READ','HR_DEVELOPMENT_MANAGE')
ON CONFLICT DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code) VALUES
 ('FINANCE_VIEWER','HR_DEVELOPMENT_READ'),
 ('FINANCE_ACCOUNTANT','HR_DEVELOPMENT_READ'),
 ('FINANCE_ACCOUNTANT','HR_DEVELOPMENT_MANAGE')
ON CONFLICT DO NOTHING;

CREATE TABLE employee_training_courses(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL,
 course_code varchar(50) NOT NULL, course_name varchar(200) NOT NULL,
 provider_name varchar(180) NOT NULL DEFAULT '',
 delivery_mode varchar(12) NOT NULL,
 duration_hours numeric(10,2) NOT NULL,
 is_mandatory boolean NOT NULL DEFAULT false,
 is_active boolean NOT NULL DEFAULT true,
 created_by uuid NOT NULL, created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_training_course_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT uq_training_course_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_training_course_code UNIQUE(tenant_id,company_id,course_code),
 CONSTRAINT ck_training_course_mode CHECK(delivery_mode IN('IN_PERSON','ONLINE','HYBRID')),
 CONSTRAINT ck_training_course_duration CHECK(duration_hours>0 AND duration_hours<=10000),
 CONSTRAINT ck_training_course_name CHECK(length(btrim(course_name)) BETWEEN 1 AND 200)
);
CREATE TABLE employee_training_enrollments(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL,
 employee_id uuid NOT NULL, course_id uuid NOT NULL,
 enrollment_number varchar(60) NOT NULL,
 enrollment_status varchar(12) NOT NULL DEFAULT 'PLANNED',
 planned_start date NOT NULL, planned_end date NOT NULL,
 actual_start date, completed_at timestamptz,
 score numeric(8,3), passed boolean,
 certificate_number varchar(100) NOT NULL DEFAULT '',
 notes varchar(1000) NOT NULL DEFAULT '',
 created_by uuid NOT NULL, created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_training_enrollment_employee FOREIGN KEY(tenant_id,company_id,employee_id) REFERENCES employees(tenant_id,company_id,id),
 CONSTRAINT fk_training_enrollment_course FOREIGN KEY(tenant_id,company_id,course_id) REFERENCES employee_training_courses(tenant_id,company_id,id),
 CONSTRAINT uq_training_enrollment_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_training_enrollment_number UNIQUE(tenant_id,company_id,enrollment_number),
 CONSTRAINT ck_training_enrollment_status CHECK(enrollment_status IN('PLANNED','IN_PROGRESS','COMPLETED','CANCELLED')),
 CONSTRAINT ck_training_enrollment_dates CHECK(planned_end>=planned_start),
 CONSTRAINT ck_training_enrollment_score CHECK(score IS NULL OR score BETWEEN 0 AND 100),
 CONSTRAINT ck_training_enrollment_lifecycle CHECK(
  (enrollment_status='PLANNED' AND actual_start IS NULL AND completed_at IS NULL AND passed IS NULL) OR
  (enrollment_status='IN_PROGRESS' AND actual_start IS NOT NULL AND completed_at IS NULL AND passed IS NULL) OR
  (enrollment_status='COMPLETED' AND actual_start IS NOT NULL AND completed_at IS NOT NULL AND passed IS NOT NULL) OR
  (enrollment_status='CANCELLED' AND completed_at IS NULL AND passed IS NULL)
 )
);
CREATE INDEX ix_training_employee_history ON employee_training_enrollments(tenant_id,company_id,employee_id,planned_start DESC);

CREATE OR REPLACE FUNCTION guard_employee_training_enrollment()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP='INSERT' THEN
  IF NEW.enrollment_status<>'PLANNED' THEN RAISE EXCEPTION 'Training enrollment must start PLANNED'; END IF;
  RETURN NEW;
 END IF;
 IF TG_OP='DELETE' THEN
  IF OLD.enrollment_status<>'PLANNED' THEN RAISE EXCEPTION 'Only planned training enrollments can be deleted'; END IF;
  RETURN OLD;
 END IF;
 IF (NEW.tenant_id,NEW.company_id,NEW.employee_id,NEW.course_id,NEW.enrollment_number,NEW.planned_start,NEW.planned_end,NEW.created_by,NEW.created_at)
  IS DISTINCT FROM (OLD.tenant_id,OLD.company_id,OLD.employee_id,OLD.course_id,OLD.enrollment_number,OLD.planned_start,OLD.planned_end,OLD.created_by,OLD.created_at)
 THEN RAISE EXCEPTION 'Training enrollment identity and planned dates are immutable'; END IF;
 IF OLD.enrollment_status='PLANNED' AND NEW.enrollment_status='IN_PROGRESS' THEN
  IF NEW.actual_start IS NULL THEN RAISE EXCEPTION 'Training actual start date is required'; END IF;
 ELSIF OLD.enrollment_status='IN_PROGRESS' AND NEW.enrollment_status='COMPLETED' THEN
  IF NEW.completed_at IS NULL OR NEW.passed IS NULL THEN RAISE EXCEPTION 'Training completion result is required'; END IF;
 ELSIF OLD.enrollment_status='PLANNED' AND NEW.enrollment_status='CANCELLED' THEN
  IF NEW.actual_start IS NOT NULL OR NEW.completed_at IS NOT NULL THEN RAISE EXCEPTION 'Cancelled planned training cannot have actual dates'; END IF;
 ELSE RAISE EXCEPTION 'Invalid training enrollment transition'; END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_employee_training_enrollment_guard
 BEFORE INSERT OR UPDATE OR DELETE ON employee_training_enrollments
 FOR EACH ROW EXECUTE FUNCTION guard_employee_training_enrollment();

CREATE TABLE employee_performance_reviews(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL,
 review_code varchar(60) NOT NULL,
 employee_id uuid NOT NULL, reviewer_employee_id uuid NOT NULL,
 period_start date NOT NULL, period_end date NOT NULL,
 review_status varchar(12) NOT NULL DEFAULT 'DRAFT',
 overall_rating numeric(4,2),
 goals jsonb NOT NULL DEFAULT '[]'::jsonb,
 strengths text NOT NULL DEFAULT '', development_areas text NOT NULL DEFAULT '',
 employee_comment text NOT NULL DEFAULT '',
 created_by uuid NOT NULL, created_at timestamptz NOT NULL DEFAULT now(),
 submitted_by uuid, submitted_at timestamptz,
 acknowledged_at timestamptz,
 CONSTRAINT fk_performance_employee FOREIGN KEY(tenant_id,company_id,employee_id) REFERENCES employees(tenant_id,company_id,id),
 CONSTRAINT fk_performance_reviewer FOREIGN KEY(tenant_id,company_id,reviewer_employee_id) REFERENCES employees(tenant_id,company_id,id),
 CONSTRAINT uq_performance_review_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_performance_review_code UNIQUE(tenant_id,company_id,review_code),
 CONSTRAINT ck_performance_review_separation CHECK(employee_id<>reviewer_employee_id),
 CONSTRAINT ck_performance_review_dates CHECK(period_end>=period_start),
 CONSTRAINT ck_performance_review_rating CHECK(overall_rating IS NULL OR overall_rating BETWEEN 1 AND 5),
 CONSTRAINT ck_performance_review_status CHECK(review_status IN('DRAFT','SUBMITTED','ACKNOWLEDGED')),
 CONSTRAINT ck_performance_review_lifecycle CHECK(
  (review_status='DRAFT' AND submitted_by IS NULL AND submitted_at IS NULL AND acknowledged_at IS NULL) OR
  (review_status='SUBMITTED' AND submitted_by IS NOT NULL AND submitted_at IS NOT NULL AND acknowledged_at IS NULL) OR
  (review_status='ACKNOWLEDGED' AND submitted_by IS NOT NULL AND submitted_at IS NOT NULL AND acknowledged_at IS NOT NULL)
 ),
 CONSTRAINT ck_performance_review_goals CHECK(jsonb_typeof(goals)='array')
);
CREATE INDEX ix_performance_reviews_employee_period ON employee_performance_reviews(tenant_id,company_id,employee_id,period_end DESC);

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
  IF NEW.submitted_by IS NULL OR NEW.submitted_at IS NULL OR NEW.overall_rating IS NULL THEN
   RAISE EXCEPTION 'A rating and submission metadata are required';
  END IF;
 ELSIF OLD.review_status='SUBMITTED' AND NEW.review_status='ACKNOWLEDGED' THEN
  IF NEW.acknowledged_at IS NULL THEN RAISE EXCEPTION 'Employee acknowledgement timestamp is required'; END IF;
  IF (NEW.overall_rating,NEW.goals,NEW.strengths,NEW.development_areas,NEW.submitted_by,NEW.submitted_at)
   IS DISTINCT FROM (OLD.overall_rating,OLD.goals,OLD.strengths,OLD.development_areas,OLD.submitted_by,OLD.submitted_at)
  THEN RAISE EXCEPTION 'Submitted performance review content is immutable'; END IF;
 ELSE RAISE EXCEPTION 'Invalid performance review transition'; END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER trg_employee_performance_review_guard
 BEFORE INSERT OR UPDATE OR DELETE ON employee_performance_reviews
 FOR EACH ROW EXECUTE FUNCTION guard_employee_performance_review();

DO $$
DECLARE t text;
BEGIN
 FOREACH t IN ARRAY ARRAY['employee_training_courses','employee_training_enrollments','employee_performance_reviews'] LOOP
  EXECUTE format('ALTER TABLE %I ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('CREATE POLICY %I ON %I USING(tenant_id=nullif(current_setting(''app.tenant_id'',true),'''')::uuid) WITH CHECK(tenant_id=nullif(current_setting(''app.tenant_id'',true),'''')::uuid)','tenant_isolation_'||t,t);
  EXECUTE format('ALTER TABLE %I FORCE ROW LEVEL SECURITY',t);
  EXECUTE format('GRANT SELECT,INSERT,UPDATE,DELETE ON TABLE %I TO samaneh_runtime',t);
 END LOOP;
END $$;

COMMIT;

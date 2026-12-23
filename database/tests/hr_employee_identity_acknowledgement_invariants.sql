-- Rollback-only checks for employee identity ownership of performance acknowledgements.
BEGIN;
DO $$$
BEGIN
 IF NOT EXISTS(SELECT 1 FROM information_schema.columns WHERE table_name='employees' AND column_name='user_id') THEN
  RAISE EXCEPTION 'Employee identity link is missing';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_indexes WHERE indexname='uq_employee_company_user') THEN
  RAISE EXCEPTION 'An authenticated user must map to at most one employee per company';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM information_schema.columns WHERE table_name='employee_performance_reviews' AND column_name='acknowledged_by') THEN
  RAISE EXCEPTION 'Performance acknowledgement actor is not persisted';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_constraint WHERE conname='ck_performance_review_lifecycle') THEN
  RAISE EXCEPTION 'Performance review lifecycle metadata constraint is missing';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM authorization_permissions WHERE permission_code='HR_PERFORMANCE_ACKNOWLEDGE') THEN
  RAISE EXCEPTION 'Employee acknowledgement permission is missing';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM role_permissions WHERE role_code='FINANCE_VIEWER' AND permission_code='HR_PERFORMANCE_ACKNOWLEDGE') THEN
  RAISE EXCEPTION 'Employee self-acknowledgement must be available to a viewer member';
 END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_trigger WHERE tgname='trg_employee_performance_review_guard' AND NOT tgisinternal) THEN
  RAISE EXCEPTION 'Performance review trigger must enforce acknowledgement metadata';
 END IF;
END $$;

DO $$
DECLARE
 t uuid:=gen_random_uuid(); c uuid:=gen_random_uuid(); employee_id uuid:=gen_random_uuid();
 reviewer_id uuid:=gen_random_uuid(); employee_user uuid:=gen_random_uuid(); reviewer_user uuid:=gen_random_uuid();
 review_id uuid:=gen_random_uuid(); blocked boolean;
BEGIN
 INSERT INTO tenants(id,tenant_code,display_name) VALUES(t,'HRACK-'||replace(t::text,'-',''),'HR acknowledgement test');
 PERFORM set_config('app.tenant_id',t::text,true);
 INSERT INTO companies(id,tenant_id,company_code,legal_name,functional_currency)
 VALUES(c,t,'HRACK','HR acknowledgement test','IRR');
 INSERT INTO company_memberships(tenant_id,company_id,user_id,role_code,is_active) VALUES
  (t,c,employee_user,'FINANCE_VIEWER',true),(t,c,reviewer_user,'FINANCE_ADMIN',true);
 INSERT INTO employees(id,tenant_id,company_id,employee_number,first_name,last_name,hire_date,employee_status,created_by,user_id)
 VALUES(employee_id,t,c,'EMP-ACK','Employee','Test',current_date,'ACTIVE',reviewer_user,employee_user),
       (reviewer_id,t,c,'REV-ACK','Reviewer','Test',current_date,'ACTIVE',reviewer_user,reviewer_user);
 INSERT INTO employee_performance_reviews(id,tenant_id,company_id,review_code,employee_id,reviewer_employee_id,period_start,period_end,goals,created_by)
 VALUES(review_id,t,c,'REV-ACK-1',employee_id,reviewer_id,current_date-30,current_date,'[]'::jsonb,reviewer_user);
 UPDATE employee_performance_reviews SET review_status='SUBMITTED',overall_rating=4,submitted_by=reviewer_user,submitted_at=now()
 WHERE tenant_id=t AND company_id=c AND id=review_id;
 blocked:=false;
 BEGIN
  UPDATE employee_performance_reviews SET review_status='ACKNOWLEDGED',acknowledged_at=now(),acknowledged_by=reviewer_user
   WHERE tenant_id=t AND company_id=c AND id=review_id;
 EXCEPTION WHEN raise_exception THEN blocked:=true;
 END;
 IF NOT blocked THEN RAISE EXCEPTION 'A reviewer or manager was allowed to acknowledge on behalf of the employee'; END IF;
 UPDATE employee_performance_reviews SET review_status='ACKNOWLEDGED',acknowledged_at=now(),acknowledged_by=employee_user
  WHERE tenant_id=t AND company_id=c AND id=review_id;
 IF NOT EXISTS(SELECT 1 FROM employee_performance_reviews WHERE tenant_id=t AND company_id=c AND id=review_id AND acknowledged_by=employee_user) THEN
  RAISE EXCEPTION 'The linked active employee could not acknowledge their own review';
 END IF;
END $$;
ROLLBACK;

BEGIN;
ALTER TABLE payroll_runs
 ADD COLUMN approved_by uuid,
 ADD COLUMN approved_at timestamptz,
 ADD CONSTRAINT fk_payroll_run_approver FOREIGN KEY(tenant_id,company_id,approved_by) REFERENCES company_memberships(tenant_id,company_id,user_id),
 ADD CONSTRAINT ck_payroll_run_approval_state CHECK(
   (run_status='CALCULATED' AND approved_by IS NULL AND approved_at IS NULL) OR
   (run_status IN('APPROVED','POSTED') AND approved_by IS NOT NULL AND approved_at IS NOT NULL)
 );
DROP TRIGGER trg_payroll_runs_immutable ON payroll_runs;
CREATE OR REPLACE FUNCTION guard_payroll_run_approval_transition() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_OP='DELETE' THEN RAISE EXCEPTION 'Payroll run snapshots cannot be deleted'; END IF;
 IF OLD.run_status='CALCULATED' AND NEW.run_status='APPROVED'
    AND OLD.approved_by IS NULL AND OLD.approved_at IS NULL
    AND NEW.approved_by IS NOT NULL AND NEW.approved_at IS NOT NULL
    AND (to_jsonb(NEW)-ARRAY['run_status','approved_by','approved_at'])
        IS NOT DISTINCT FROM (to_jsonb(OLD)-ARRAY['run_status','approved_by','approved_at'])
 THEN RETURN NEW; END IF;
 RAISE EXCEPTION 'Only the controlled CALCULATED to APPROVED transition is permitted';
END $$;
CREATE TRIGGER trg_payroll_runs_immutable BEFORE UPDATE OR DELETE ON payroll_runs
 FOR EACH ROW EXECUTE FUNCTION guard_payroll_run_approval_transition();
COMMIT;
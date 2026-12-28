-- Stage 7 batch 33: registered service assets, warranty claims and repair work orders.
BEGIN;

INSERT INTO authorization_permissions(permission_code,description) VALUES
 ('WARRANTY_READ','مشاهده دارایی‌های تحت پوشش و پرونده‌های ضمانت'),
 ('WARRANTY_MANAGE','ثبت دارایی، ضمانت و پرونده‌های خدمات پس از فروش'),
 ('SERVICE_WORK_READ','مشاهده دستورکارها و عملیات تعمیر'),
 ('SERVICE_WORK_MANAGE','ایجاد و مدیریت دستورکارهای تعمیر و بازدید')
ON CONFLICT(permission_code) DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code)
SELECT 'FINANCE_ADMIN',permission_code FROM authorization_permissions
WHERE permission_code IN('WARRANTY_READ','WARRANTY_MANAGE','SERVICE_WORK_READ','SERVICE_WORK_MANAGE')
ON CONFLICT DO NOTHING;
INSERT INTO role_permissions(role_code,permission_code) VALUES
 ('FINANCE_VIEWER','WARRANTY_READ'),('FINANCE_VIEWER','SERVICE_WORK_READ'),
 ('FINANCE_ACCOUNTANT','WARRANTY_READ'),('FINANCE_ACCOUNTANT','WARRANTY_MANAGE'),
 ('FINANCE_ACCOUNTANT','SERVICE_WORK_READ'),('FINANCE_ACCOUNTANT','SERVICE_WORK_MANAGE')
ON CONFLICT DO NOTHING;

CREATE TABLE service_registered_assets(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL,
 asset_tag varchar(60) NOT NULL, item_id uuid NOT NULL, serial_id uuid,
 owner_partner_id uuid NOT NULL, contract_id uuid,
 installed_at date NOT NULL, warranty_starts_on date NOT NULL, warranty_ends_on date NOT NULL,
 location_description varchar(300) NOT NULL DEFAULT '',
 status varchar(16) NOT NULL DEFAULT 'ACTIVE',
 notes varchar(1500) NOT NULL DEFAULT '',
 registered_by uuid NOT NULL, registered_at timestamptz NOT NULL DEFAULT now(),
 updated_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_service_asset_company FOREIGN KEY(tenant_id,company_id) REFERENCES companies(tenant_id,id),
 CONSTRAINT fk_service_asset_item FOREIGN KEY(tenant_id,company_id,item_id) REFERENCES inventory_items(tenant_id,company_id,id),
 CONSTRAINT fk_service_asset_serial FOREIGN KEY(tenant_id,company_id,serial_id,item_id) REFERENCES inventory_serials(tenant_id,company_id,id,item_id),
 CONSTRAINT fk_service_asset_owner FOREIGN KEY(tenant_id,company_id,owner_partner_id) REFERENCES business_partners(tenant_id,company_id,id),
 CONSTRAINT fk_service_asset_contract FOREIGN KEY(tenant_id,company_id,contract_id) REFERENCES business_contracts(tenant_id,company_id,id),
 CONSTRAINT uq_service_asset_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_service_asset_tag UNIQUE(tenant_id,company_id,asset_tag),
 CONSTRAINT uq_service_asset_serial UNIQUE(tenant_id,company_id,serial_id),
 CONSTRAINT ck_service_asset_tag CHECK(length(btrim(asset_tag)) BETWEEN 1 AND 60),
 CONSTRAINT ck_service_asset_dates CHECK(warranty_starts_on>=installed_at AND warranty_ends_on>=warranty_starts_on),
 CONSTRAINT ck_service_asset_status CHECK(status IN('ACTIVE','SUSPENDED','RETIRED')),
 CONSTRAINT ck_service_asset_notes CHECK(length(notes)<=1500)
);
CREATE INDEX ix_service_assets_owner ON service_registered_assets(tenant_id,company_id,owner_partner_id,status);
CREATE INDEX ix_service_assets_warranty ON service_registered_assets(tenant_id,company_id,warranty_ends_on) WHERE status='ACTIVE';

CREATE TABLE service_warranty_claims(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL, claim_number varchar(50) NOT NULL,
 asset_id uuid NOT NULL, service_case_id uuid,
 reported_at timestamptz NOT NULL DEFAULT now(), failure_description varchar(3000) NOT NULL,
 status varchar(18) NOT NULL DEFAULT 'SUBMITTED',
 decision_note varchar(2000) NOT NULL DEFAULT '',
 decided_by uuid, decided_at timestamptz,
 created_by uuid NOT NULL, created_at timestamptz NOT NULL DEFAULT now(), updated_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_warranty_claim_asset FOREIGN KEY(tenant_id,company_id,asset_id) REFERENCES service_registered_assets(tenant_id,company_id,id),
 CONSTRAINT fk_warranty_claim_case FOREIGN KEY(tenant_id,company_id,service_case_id) REFERENCES crm_service_cases(tenant_id,company_id,id),
 CONSTRAINT uq_warranty_claim_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_warranty_claim_number UNIQUE(tenant_id,company_id,claim_number),
 CONSTRAINT ck_warranty_claim_status CHECK(status IN('SUBMITTED','UNDER_REVIEW','APPROVED','REJECTED','FULFILLED','CANCELLED')),
 CONSTRAINT ck_warranty_claim_failure CHECK(length(btrim(failure_description)) BETWEEN 1 AND 3000),
 CONSTRAINT ck_warranty_claim_decision CHECK((status IN('APPROVED','REJECTED','FULFILLED') AND decided_by IS NOT NULL AND decided_at IS NOT NULL) OR status NOT IN('APPROVED','REJECTED','FULFILLED'))
);
CREATE INDEX ix_warranty_claims_asset ON service_warranty_claims(tenant_id,company_id,asset_id,created_at DESC);

CREATE TABLE service_repair_work_orders(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL, work_order_number varchar(50) NOT NULL,
 asset_id uuid NOT NULL, partner_id uuid NOT NULL, service_case_id uuid, warranty_claim_id uuid, contract_id uuid,
 status varchar(18) NOT NULL DEFAULT 'OPEN',
 priority varchar(10) NOT NULL DEFAULT 'NORMAL',
 assigned_to uuid, scheduled_for timestamptz, due_at timestamptz, completed_at timestamptz,
 problem_summary varchar(2000) NOT NULL, resolution_summary varchar(3000) NOT NULL DEFAULT '',
 created_by uuid NOT NULL, created_at timestamptz NOT NULL DEFAULT now(), updated_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_service_work_asset FOREIGN KEY(tenant_id,company_id,asset_id) REFERENCES service_registered_assets(tenant_id,company_id,id),
 CONSTRAINT fk_service_work_partner FOREIGN KEY(tenant_id,company_id,partner_id) REFERENCES business_partners(tenant_id,company_id,id),
 CONSTRAINT fk_service_work_case FOREIGN KEY(tenant_id,company_id,service_case_id) REFERENCES crm_service_cases(tenant_id,company_id,id),
 CONSTRAINT fk_service_work_claim FOREIGN KEY(tenant_id,company_id,warranty_claim_id) REFERENCES service_warranty_claims(tenant_id,company_id,id),
 CONSTRAINT fk_service_work_contract FOREIGN KEY(tenant_id,company_id,contract_id) REFERENCES business_contracts(tenant_id,company_id,id),
 CONSTRAINT uq_service_work_id UNIQUE(tenant_id,company_id,id),
 CONSTRAINT uq_service_work_number UNIQUE(tenant_id,company_id,work_order_number),
 CONSTRAINT ck_service_work_status CHECK(status IN('OPEN','ASSIGNED','IN_PROGRESS','WAITING_PARTS','COMPLETED','CANCELLED')),
 CONSTRAINT ck_service_work_priority CHECK(priority IN('LOW','NORMAL','HIGH','URGENT')),
 CONSTRAINT ck_service_work_problem CHECK(length(btrim(problem_summary)) BETWEEN 1 AND 2000),
 CONSTRAINT ck_service_work_completion CHECK((status='COMPLETED' AND completed_at IS NOT NULL) OR (status<>'COMPLETED' AND completed_at IS NULL)),
 CONSTRAINT ck_service_work_dates CHECK(due_at IS NULL OR scheduled_for IS NULL OR due_at>=scheduled_for)
);
CREATE INDEX ix_service_work_queue ON service_repair_work_orders(tenant_id,company_id,status,priority,due_at);
CREATE INDEX ix_service_work_asset ON service_repair_work_orders(tenant_id,company_id,asset_id,created_at DESC);

CREATE TABLE service_work_order_tasks(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL, work_order_id uuid NOT NULL,
 task_number integer NOT NULL, description varchar(1500) NOT NULL,
 status varchar(14) NOT NULL DEFAULT 'PENDING', assigned_to uuid,
 started_at timestamptz, completed_at timestamptz,
 created_by uuid NOT NULL, created_at timestamptz NOT NULL DEFAULT now(), updated_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_service_task_work FOREIGN KEY(tenant_id,company_id,work_order_id) REFERENCES service_repair_work_orders(tenant_id,company_id,id),
 CONSTRAINT uq_service_task_number UNIQUE(tenant_id,company_id,work_order_id,task_number),
 CONSTRAINT ck_service_task_status CHECK(status IN('PENDING','IN_PROGRESS','COMPLETED','CANCELLED')),
 CONSTRAINT ck_service_task_description CHECK(length(btrim(description)) BETWEEN 1 AND 1500),
 CONSTRAINT ck_service_task_completion CHECK((status='COMPLETED' AND completed_at IS NOT NULL) OR (status<>'COMPLETED' AND completed_at IS NULL))
);
CREATE TABLE service_work_order_parts(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL, work_order_id uuid NOT NULL, item_id uuid NOT NULL,
 quantity numeric(18,6) NOT NULL, usage_note varchar(500) NOT NULL DEFAULT '',
 recorded_by uuid NOT NULL, recorded_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_service_part_work FOREIGN KEY(tenant_id,company_id,work_order_id) REFERENCES service_repair_work_orders(tenant_id,company_id,id),
 CONSTRAINT fk_service_part_item FOREIGN KEY(tenant_id,company_id,item_id) REFERENCES inventory_items(tenant_id,company_id,id),
 CONSTRAINT ck_service_part_quantity CHECK(quantity>0),
 CONSTRAINT ck_service_part_note CHECK(length(usage_note)<=500)
);
CREATE INDEX ix_service_work_parts_order ON service_work_order_parts(tenant_id,company_id,work_order_id,recorded_at);

CREATE TABLE service_field_visits(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL, work_order_id uuid NOT NULL,
 visit_number integer NOT NULL, planned_at timestamptz NOT NULL, arrived_at timestamptz,
 departed_at timestamptz, technician_id uuid NOT NULL, visit_note varchar(2000) NOT NULL DEFAULT '',
 created_by uuid NOT NULL, created_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_service_visit_work FOREIGN KEY(tenant_id,company_id,work_order_id) REFERENCES service_repair_work_orders(tenant_id,company_id,id),
 CONSTRAINT uq_service_visit_number UNIQUE(tenant_id,company_id,work_order_id,visit_number),
 CONSTRAINT ck_service_visit_times CHECK((departed_at IS NULL OR arrived_at IS NOT NULL) AND (departed_at IS NULL OR departed_at>=arrived_at)),
 CONSTRAINT ck_service_visit_note CHECK(length(visit_note)<=2000)
);

CREATE OR REPLACE FUNCTION guard_service_work_order_transition()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF (NEW.tenant_id,NEW.company_id,NEW.work_order_number,NEW.asset_id,NEW.partner_id,NEW.service_case_id,
     NEW.warranty_claim_id,NEW.contract_id,NEW.priority,NEW.problem_summary,NEW.created_by)
    IS DISTINCT FROM
    (OLD.tenant_id,OLD.company_id,OLD.work_order_number,OLD.asset_id,OLD.partner_id,OLD.service_case_id,
     OLD.warranty_claim_id,OLD.contract_id,OLD.priority,OLD.problem_summary,OLD.created_by) THEN
  RAISE EXCEPTION 'Work order source fields are immutable';
 END IF;
 IF NEW.status<>OLD.status AND NOT (
  (OLD.status='OPEN' AND NEW.status IN('ASSIGNED','IN_PROGRESS','CANCELLED')) OR
  (OLD.status='ASSIGNED' AND NEW.status IN('IN_PROGRESS','WAITING_PARTS','CANCELLED')) OR
  (OLD.status='IN_PROGRESS' AND NEW.status IN('WAITING_PARTS','COMPLETED','CANCELLED')) OR
  (OLD.status='WAITING_PARTS' AND NEW.status IN('IN_PROGRESS','CANCELLED'))
 ) THEN RAISE EXCEPTION 'Invalid work order transition: % -> %',OLD.status,NEW.status; END IF;
 NEW.updated_at=now();
 RETURN NEW;
END $$;
CREATE TRIGGER trg_service_work_order_transition BEFORE UPDATE ON service_repair_work_orders
 FOR EACH ROW EXECUTE FUNCTION guard_service_work_order_transition();


CREATE TABLE service_warranty_claim_history(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL, claim_id uuid NOT NULL,
 from_status varchar(18), to_status varchar(18) NOT NULL, note varchar(2000) NOT NULL DEFAULT '',
 changed_by uuid NOT NULL, changed_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_service_warranty_history_claim FOREIGN KEY(tenant_id,company_id,claim_id) REFERENCES service_warranty_claims(tenant_id,company_id,id),
 CONSTRAINT ck_service_warranty_history_to CHECK(to_status IN('SUBMITTED','UNDER_REVIEW','APPROVED','REJECTED','FULFILLED','CANCELLED')),
 CONSTRAINT ck_service_warranty_history_from CHECK(from_status IS NULL OR from_status IN('SUBMITTED','UNDER_REVIEW','APPROVED','REJECTED','FULFILLED','CANCELLED'))
);
CREATE INDEX ix_service_warranty_history_claim ON service_warranty_claim_history(tenant_id,company_id,claim_id,changed_at DESC);

CREATE TABLE service_work_order_history(
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 tenant_id uuid NOT NULL, company_id uuid NOT NULL, work_order_id uuid NOT NULL,
 from_status varchar(18), to_status varchar(18) NOT NULL, note varchar(2000) NOT NULL DEFAULT '',
 changed_by uuid NOT NULL, changed_at timestamptz NOT NULL DEFAULT now(),
 CONSTRAINT fk_service_work_history_order FOREIGN KEY(tenant_id,company_id,work_order_id) REFERENCES service_repair_work_orders(tenant_id,company_id,id),
 CONSTRAINT ck_service_work_history_to CHECK(to_status IN('OPEN','ASSIGNED','IN_PROGRESS','WAITING_PARTS','COMPLETED','CANCELLED')),
 CONSTRAINT ck_service_work_history_from CHECK(from_status IS NULL OR from_status IN('OPEN','ASSIGNED','IN_PROGRESS','WAITING_PARTS','COMPLETED','CANCELLED'))
);
CREATE INDEX ix_service_work_history_order ON service_work_order_history(tenant_id,company_id,work_order_id,changed_at DESC);

CREATE OR REPLACE FUNCTION prevent_service_history_mutation()
RETURNS trigger LANGUAGE plpgsql AS $service_history$
BEGIN
 RAISE EXCEPTION 'Service workflow history is append-only';
END $service_history$;
CREATE TRIGGER trg_service_warranty_history_immutable BEFORE UPDATE OR DELETE ON service_warranty_claim_history
 FOR EACH ROW EXECUTE FUNCTION prevent_service_history_mutation();
CREATE TRIGGER trg_service_work_history_immutable BEFORE UPDATE OR DELETE ON service_work_order_history
 FOR EACH ROW EXECUTE FUNCTION prevent_service_history_mutation();
CREATE TRIGGER trg_service_work_parts_immutable BEFORE UPDATE OR DELETE ON service_work_order_parts
 FOR EACH ROW EXECUTE FUNCTION prevent_service_history_mutation();
CREATE TRIGGER trg_service_field_visits_immutable BEFORE UPDATE OR DELETE ON service_field_visits
 FOR EACH ROW EXECUTE FUNCTION prevent_service_history_mutation();

DO $service_rls$
DECLARE t text;
BEGIN
 FOREACH t IN ARRAY ARRAY['service_registered_assets','service_warranty_claims','service_repair_work_orders','service_work_order_tasks','service_work_order_parts','service_field_visits','service_warranty_claim_history','service_work_order_history'] LOOP
  EXECUTE format('ALTER TABLE %I ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('ALTER TABLE %I FORCE ROW LEVEL SECURITY',t);
  EXECUTE format('CREATE POLICY %I ON %I USING(tenant_id=nullif(current_setting(''app.tenant_id'',true),'''')::uuid) WITH CHECK(tenant_id=nullif(current_setting(''app.tenant_id'',true),'''')::uuid)','tenant_isolation_'||t,t);
 END LOOP;
END $service_rls$;
GRANT SELECT,INSERT,UPDATE ON TABLE service_registered_assets,service_warranty_claims,service_repair_work_orders,service_work_order_tasks TO samaneh_runtime;
GRANT SELECT,INSERT ON TABLE service_work_order_parts,service_field_visits,service_warranty_claim_history,service_work_order_history TO samaneh_runtime;
COMMIT;

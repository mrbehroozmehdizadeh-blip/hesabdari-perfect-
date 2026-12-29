DO $$
DECLARE
    role_row record;
    tenant_table record;
BEGIN
    SELECT rolsuper, rolcreatedb, rolcreaterole, rolinherit, rolbypassrls, rolcanlogin, rolreplication
      INTO role_row FROM pg_roles WHERE rolname='samaneh_runtime';
    IF NOT FOUND THEN RAISE EXCEPTION 'samaneh_runtime role is missing'; END IF;
    IF role_row.rolsuper OR role_row.rolcreatedb OR role_row.rolcreaterole
       OR role_row.rolinherit OR role_row.rolbypassrls OR role_row.rolreplication OR NOT role_row.rolcanlogin THEN
        RAISE EXCEPTION 'samaneh_runtime must be LOGIN, NOSUPERUSER, NOCREATEDB, NOCREATEROLE, NOINHERIT and NOBYPASSRLS';
    END IF;
    IF has_schema_privilege('samaneh_runtime','public','CREATE') THEN
        RAISE EXCEPTION 'samaneh_runtime must not create objects in public schema';
    END IF;
    IF EXISTS (
        SELECT 1 FROM pg_auth_members
         WHERE member=(SELECT oid FROM pg_roles WHERE rolname='samaneh_runtime')
    ) THEN
        RAISE EXCEPTION 'samaneh_runtime must not inherit or be able to SET ROLE to another role';
    END IF;
    IF EXISTS (
        SELECT 1 FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
         WHERE n.nspname='public' AND c.relowner=(SELECT oid FROM pg_roles WHERE rolname='samaneh_runtime')
    ) THEN
        RAISE EXCEPTION 'samaneh_runtime must not own schema objects';
    END IF;
    IF has_table_privilege('samaneh_runtime','public.company_roles','INSERT')
       OR has_table_privilege('samaneh_runtime','public.company_roles','UPDATE')
       OR has_table_privilege('samaneh_runtime','public.company_roles','DELETE')
       OR has_table_privilege('samaneh_runtime','public.role_permissions','INSERT')
       OR has_table_privilege('samaneh_runtime','public.role_permissions','UPDATE')
       OR has_table_privilege('samaneh_runtime','public.role_permissions','DELETE')
       OR has_table_privilege('samaneh_runtime','public.authorization_permissions','INSERT')
       OR has_table_privilege('samaneh_runtime','public.authorization_permissions','UPDATE')
       OR has_table_privilege('samaneh_runtime','public.authorization_permissions','DELETE') THEN
        RAISE EXCEPTION 'Global authorization catalogs must be read-only for samaneh_runtime';
    END IF;
    IF to_regclass('public.schema_migrations') IS NOT NULL
       AND has_table_privilege('samaneh_runtime','public.schema_migrations','SELECT') THEN
        RAISE EXCEPTION 'samaneh_runtime must not read the migration ledger';
    END IF;

    FOR tenant_table IN
        SELECT c.oid,c.relname,c.relrowsecurity,c.relforcerowsecurity
          FROM pg_class c
          JOIN pg_namespace n ON n.oid=c.relnamespace
         WHERE n.nspname='public' AND c.relkind IN ('r','p')
           AND EXISTS (
               SELECT 1 FROM information_schema.columns col
                WHERE col.table_schema='public' AND col.table_name=c.relname
                  AND col.column_name='tenant_id'
           )
    LOOP
        IF NOT tenant_table.relrowsecurity OR NOT tenant_table.relforcerowsecurity THEN
            RAISE EXCEPTION 'Tenant table public.% must ENABLE and FORCE row-level security',tenant_table.relname;
        END IF;
        IF NOT EXISTS (
            SELECT 1 FROM pg_policy p
             WHERE p.polrelid=tenant_table.oid
               AND (
                   COALESCE(pg_get_expr(p.polqual,p.polrelid),'') ILIKE '%app.tenant_id%'
                   OR COALESCE(pg_get_expr(p.polwithcheck,p.polrelid),'') ILIKE '%app.tenant_id%'
               )
        ) THEN
            RAISE EXCEPTION 'Tenant table public.% has no policy bound to app.tenant_id',tenant_table.relname;
        END IF;
        IF EXISTS (
            SELECT 1 FROM pg_policy p
             WHERE p.polrelid=tenant_table.oid AND p.polpermissive
               AND COALESCE(pg_get_expr(p.polqual,p.polrelid),'') NOT ILIKE '%app.tenant_id%'
               AND COALESCE(pg_get_expr(p.polwithcheck,p.polrelid),'') NOT ILIKE '%app.tenant_id%'
        ) THEN
            RAISE EXCEPTION 'Tenant table public.% has a permissive policy without tenant context',tenant_table.relname;
        END IF;
        IF tenant_table.relname IN ('audit_events','treasury_instrument_invoice_allocation_reversals','exchange_rate_quotes','fx_exposure_snapshots','inventory_lots','inventory_serials','inventory_movement_tracking','inventory_movement_tracking_completions','production_quality_inspections','equipment_maintenance_events','crm_service_case_history','business_document_versions','business_correspondence_history','service_work_order_parts','service_field_visits','service_warranty_claim_history','service_work_order_history','supplier_collaboration_messages','supplier_collaboration_history','analytics_report_run_results','analytics_kpi_snapshots','analytics_kpi_alert_history','inventory_item_unit_conversions') THEN
            IF NOT has_table_privilege('samaneh_runtime',format('public.%I',tenant_table.relname),'SELECT')
               OR NOT has_table_privilege('samaneh_runtime',format('public.%I',tenant_table.relname),'INSERT')
               OR has_table_privilege('samaneh_runtime',format('public.%I',tenant_table.relname),'UPDATE')
               OR has_table_privilege('samaneh_runtime',format('public.%I',tenant_table.relname),'DELETE') THEN
                RAISE EXCEPTION 'Append-only SELECT/INSERT grants are incorrect for public.%',tenant_table.relname;
            END IF;
        ELSIF tenant_table.relname IN ('crm_service_cases','business_documents','business_correspondence','service_registered_assets','service_warranty_claims','service_repair_work_orders','service_work_order_tasks','supplier_portal_memberships','supplier_collaboration_requests','analytics_report_definitions','analytics_report_versions','analytics_report_runs','analytics_kpi_definitions','analytics_dashboards','analytics_dashboard_versions','analytics_kpi_alert_rules','analytics_kpi_alert_events') THEN
            IF NOT has_table_privilege('samaneh_runtime',format('public.%I',tenant_table.relname),'SELECT')
               OR NOT has_table_privilege('samaneh_runtime',format('public.%I',tenant_table.relname),'INSERT')
               OR NOT has_table_privilege('samaneh_runtime',format('public.%I',tenant_table.relname),'UPDATE')
               OR has_table_privilege('samaneh_runtime',format('public.%I',tenant_table.relname),'DELETE') THEN
                RAISE EXCEPTION 'Protected business record grants are incorrect for public.%',tenant_table.relname;
            END IF;
        ELSE
            IF NOT has_table_privilege('samaneh_runtime',format('public.%I',tenant_table.relname),'SELECT')
               OR NOT has_table_privilege('samaneh_runtime',format('public.%I',tenant_table.relname),'INSERT')
               OR NOT has_table_privilege('samaneh_runtime',format('public.%I',tenant_table.relname),'UPDATE')
               OR NOT has_table_privilege('samaneh_runtime',format('public.%I',tenant_table.relname),'DELETE') THEN
                RAISE EXCEPTION 'Runtime CRUD grants are incomplete for public.%',tenant_table.relname;
            END IF;
        END IF;
    END LOOP;
END $$;

BEGIN;
INSERT INTO tenants(id,tenant_code,display_name) VALUES
 ('aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa','RLS-TEST-A','RLS runtime test A'),
 ('bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb','RLS-TEST-B','RLS runtime test B');
INSERT INTO companies(id,tenant_id,company_code,legal_name,functional_currency) VALUES
 ('aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaa0001','aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa','RLS-A','Tenant A','IRR'),
 ('bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbb001','bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb','RLS-B','Tenant B','IRR');
SET LOCAL ROLE samaneh_runtime;
SELECT set_config('app.tenant_id','aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa',true);
DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM companies WHERE id='aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaa0001') THEN
        RAISE EXCEPTION 'Runtime role cannot read its own tenant row';
    END IF;
    IF EXISTS (SELECT 1 FROM companies WHERE id='bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbb001') THEN
        RAISE EXCEPTION 'Runtime role can read another tenant row';
    END IF;
    BEGIN
        INSERT INTO companies(id,tenant_id,company_code,legal_name,functional_currency)
        VALUES ('bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbb002','bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb','RLS-BLOCK','Blocked cross-tenant write','IRR');
        RAISE EXCEPTION 'Runtime role inserted a row for another tenant';
    EXCEPTION WHEN insufficient_privilege THEN
        NULL;
    END;
END $$;
ROLLBACK;

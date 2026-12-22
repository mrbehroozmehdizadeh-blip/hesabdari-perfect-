-- Separate schema migration ownership from the API runtime identity.
-- The psql variable is supplied by the deployment secret SAMANEH_RUNTIME_PASSWORD.
SELECT length(:'runtime_password') >= 32 AS runtime_password_is_strong \gset
\if :runtime_password_is_strong
\else
    \echo 'SAMANEH_RUNTIME_PASSWORD must contain at least 32 characters'
    \quit 3
\endif
BEGIN;

SELECT format(
    'CREATE ROLE samaneh_runtime LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOBYPASSRLS PASSWORD %L',
    :'runtime_password'
)
WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'samaneh_runtime')
\gexec

ALTER ROLE samaneh_runtime
    LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOBYPASSRLS
    PASSWORD :'runtime_password';

REVOKE CREATE ON SCHEMA public FROM PUBLIC;
GRANT USAGE ON SCHEMA public TO samaneh_runtime;
REVOKE ALL ON ALL TABLES IN SCHEMA public FROM samaneh_runtime;
REVOKE ALL ON ALL SEQUENCES IN SCHEMA public FROM samaneh_runtime;

DO $$
DECLARE
    tenant_table record;
BEGIN
    FOR tenant_table IN
        SELECT c.oid, c.relname
          FROM pg_class c
          JOIN pg_namespace n ON n.oid = c.relnamespace
         WHERE n.nspname = 'public'
           AND c.relkind IN ('r','p')
           AND EXISTS (
               SELECT 1
                 FROM information_schema.columns col
                WHERE col.table_schema = 'public'
                  AND col.table_name = c.relname
                  AND col.column_name = 'tenant_id'
           )
         ORDER BY c.relname
    LOOP
        IF NOT EXISTS (
            SELECT 1
              FROM pg_policy p
             WHERE p.polrelid = tenant_table.oid
               AND (
                   COALESCE(pg_get_expr(p.polqual, p.polrelid), '') ILIKE '%app.tenant_id%'
                   OR COALESCE(pg_get_expr(p.polwithcheck, p.polrelid), '') ILIKE '%app.tenant_id%'
               )
        ) THEN
            RAISE EXCEPTION 'Tenant-scoped table public.% has no policy bound to app.tenant_id',
                tenant_table.relname;
        END IF;

        IF EXISTS (
            SELECT 1
              FROM pg_policy p
             WHERE p.polrelid = tenant_table.oid
               AND p.polpermissive
               AND COALESCE(pg_get_expr(p.polqual, p.polrelid), '') NOT ILIKE '%app.tenant_id%'
               AND COALESCE(pg_get_expr(p.polwithcheck, p.polrelid), '') NOT ILIKE '%app.tenant_id%'
        ) THEN
            RAISE EXCEPTION 'Tenant-scoped table public.% has a permissive policy without tenant context',
                tenant_table.relname;
        END IF;

        EXECUTE format('ALTER TABLE public.%I ENABLE ROW LEVEL SECURITY', tenant_table.relname);
        EXECUTE format('ALTER TABLE public.%I FORCE ROW LEVEL SECURITY', tenant_table.relname);
        IF tenant_table.relname='audit_events' THEN
            EXECUTE 'GRANT SELECT, INSERT ON TABLE public.audit_events TO samaneh_runtime';
        ELSE
            EXECUTE format(
                'GRANT SELECT, INSERT, UPDATE, DELETE ON TABLE public.%I TO samaneh_runtime',
                tenant_table.relname
            );
        END IF;
    END LOOP;
END $$;

GRANT SELECT ON TABLE
    public.authorization_permissions,
    public.company_roles,
    public.role_permissions
TO samaneh_runtime;

GRANT USAGE, SELECT, UPDATE ON ALL SEQUENCES IN SCHEMA public TO samaneh_runtime;

DO $$
BEGIN
    EXECUTE format('GRANT CONNECT ON DATABASE %I TO samaneh_runtime', current_database());
END $$;

COMMIT;

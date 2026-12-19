-- ============================================================================
-- D17: the running API connects as caratflow_app, a login that owns nothing.
-- Migrations, seeds and the CLI keep the owner login. Until now the API WAS the owner, so it could
-- DISABLE TRIGGER, drop tables or INSERT invented history rows: the D6, D15 and D16 guards only
-- stopped mistakes. caratflow_app gets data rights only (no CREATE, ALTER, TRUNCATE or TRIGGER).
--
-- Backward compatible: the previous API version still connects as the owner, which keeps every right.
-- The role has no password here (scripts are in git). `migrate control` gives it LOGIN and the password
-- of ConnectionStrings:Control. The role is cluster-wide: every database in the cluster shares it.
--
-- AppRoleCheck (C#) re-checks all of this at API startup and in the tests, table by table.
-- ============================================================================

-- 1. The role. EXCEPTION: two databases of one cluster may migrate at the same time.
DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'caratflow_app') THEN
        CREATE ROLE caratflow_app NOLOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS;
    END IF;
EXCEPTION WHEN duplicate_object OR unique_violation THEN
    NULL; -- created meanwhile by the other migration
END $$;

-- 2. The database: nobody but the app (and the owner/superusers) may connect; no one may CREATE schemas
--    or TEMP tables through PUBLIC. %I quotes the name: database names come from the client code.
DO $$
BEGIN
    EXECUTE format('REVOKE ALL ON DATABASE %I FROM PUBLIC', current_database());
    EXECUTE format('GRANT CONNECT ON DATABASE %I TO caratflow_app', current_database());
END $$;

REVOKE CREATE ON SCHEMA public FROM PUBLIC;

-- 3. Every business schema: USAGE (never CREATE); full DML on tables; sequences for identity columns.
--    ALTER DEFAULT PRIVILEGES: tables and sequences a LATER migration creates in these schemas (as the same
--    owner login) get the same rights automatically. A new schema needs its own grant in its migration;
--    AppRoleCheck refuses to start until it has one.
DO $$
DECLARE
    s TEXT;
BEGIN
    FOR s IN
        SELECT nspname FROM pg_namespace
        WHERE nspname NOT IN ('public', 'information_schema') AND nspname NOT LIKE 'pg\_%'
        ORDER BY nspname
    LOOP
        EXECUTE format('GRANT USAGE ON SCHEMA %I TO caratflow_app', s);
        EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA %I TO caratflow_app', s);
        EXECUTE format('GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA %I TO caratflow_app', s);
        EXECUTE format('ALTER DEFAULT PRIVILEGES IN SCHEMA %I GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO caratflow_app', s);
        EXECUTE format('ALTER DEFAULT PRIVILEGES IN SCHEMA %I GRANT USAGE, SELECT ON SEQUENCES TO caratflow_app', s);
    END LOOP;
END $$;

-- 4. Append-only tables: the privilege is missing, not just refused by a trigger.
--    audit.row_change: read only. History is written by audit.record_row_change(), SECURITY DEFINER,
--    so it keeps working for the app without an INSERT grant (and the app cannot invent history rows).
REVOKE INSERT, UPDATE, DELETE ON audit.row_change FROM caratflow_app;
--    Stock movements are inserted by the tag save itself (D16); daily rates are add-only (D12).
REVOKE UPDATE, DELETE ON inventory.stock_movement FROM caratflow_app;
REVOKE UPDATE, DELETE ON core.daily_rates FROM caratflow_app;

-- 5. DbUp's journal: read only, so the API can refuse to start on a schema with pending scripts.
GRANT SELECT ON public.schemaversions TO caratflow_app;

-- 6. Functions and procedures: the API calls none directly. Triggers run without an EXECUTE check, so
--    taking EXECUTE away from PUBLIC (granted by default) leaves only the owner able to CALL the
--    attach_* / sync_* helpers. Default privileges do the same for routines added later.
DO $$
DECLARE
    s TEXT;
BEGIN
    FOR s IN
        SELECT nspname FROM pg_namespace
        WHERE nspname NOT IN ('public', 'information_schema') AND nspname NOT LIKE 'pg\_%'
    LOOP
        EXECUTE format('REVOKE EXECUTE ON ALL ROUTINES IN SCHEMA %I FROM PUBLIC', s);
    END LOOP;
END $$;
ALTER DEFAULT PRIVILEGES REVOKE EXECUTE ON ROUTINES FROM PUBLIC;

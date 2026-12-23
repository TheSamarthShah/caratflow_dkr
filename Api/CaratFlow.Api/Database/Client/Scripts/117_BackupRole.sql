-- ============================================================================
-- O2: caratflow_backup may READ this client database for pg_dump: CONNECT, USAGE on schemas, SELECT on
-- tables and sequences. Nothing else: no TEMP, no CREATE, owns nothing. See control script 008 for why
-- this is not pg_read_all_data (it could read pg_authid).
--
-- How every client database gets it: `migrate clients` runs this script on each existing one,
-- `client create` runs every script (this one included) on a new one, and a database restored from a
-- backup made before this script gets it from the `migrate` that follows the restore. A dump made later
-- carries the grants itself.
-- Backward compatible: the previous API version ignores this role.
-- ============================================================================

-- 1. The role (also created by control script 008; two databases may migrate at the same time).
DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'caratflow_backup') THEN
        CREATE ROLE caratflow_backup NOLOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS
            NOINHERIT CONNECTION LIMIT 3;
    END IF;
EXCEPTION WHEN duplicate_object OR unique_violation THEN
    NULL;
END $$;

-- 2. PUBLIC has no CONNECT here (script 111): grant it by name. %I quotes the name.
DO $$
BEGIN
    EXECUTE format('GRANT CONNECT ON DATABASE %I TO caratflow_backup', current_database());
END $$;

-- 3. What exists today: every schema (public holds the DbUp journal), its tables and sequences.
DO $$
DECLARE
    s TEXT;
BEGIN
    FOR s IN
        SELECT nspname FROM pg_namespace
        WHERE nspname <> 'information_schema' AND nspname NOT LIKE 'pg\_%'
        ORDER BY nspname
    LOOP
        EXECUTE format('GRANT USAGE ON SCHEMA %I TO caratflow_backup', s);
        EXECUTE format('GRANT SELECT ON ALL TABLES IN SCHEMA %I TO caratflow_backup', s);
        EXECUTE format('GRANT SELECT ON ALL SEQUENCES IN SCHEMA %I TO caratflow_backup', s);
    END LOOP;
END $$;

-- 4. What later migrations create: GLOBAL default privileges (no IN SCHEMA), so a new schema and its tables
--    need no extra line. They hold ONLY for objects created by the role running this script, i.e. the owner
--    login that runs every migration. An object another role creates is not covered: pg_dump then fails
--    with "permission denied" and the backup stops loudly (BackupRoleTests catch it in CI first).
ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO caratflow_backup;
ALTER DEFAULT PRIVILEGES GRANT SELECT ON TABLES TO caratflow_backup;
ALTER DEFAULT PRIVILEGES GRANT SELECT ON SEQUENCES TO caratflow_backup;

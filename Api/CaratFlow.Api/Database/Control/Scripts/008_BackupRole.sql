-- ============================================================================
-- O2: caratflow_backup, the login of the `backup` service (pg_dump / pg_dumpall). It may only READ:
-- CONNECT, USAGE on schemas, SELECT on tables and sequences. It owns nothing, has no TEMP, no CREATE.
--
-- Not pg_read_all_data: a member of that role skips the SELECT check on EVERY table, system catalogs
-- included, so it could read pg_authid (the owner's and caratflow_app's password verifiers). Tested
-- on PostgreSQL 18. Explicit grants leave pg_authid superuser-only.
--
-- The role has no password here (scripts are in git): `migrate` gives it LOGIN and BACKUP_DB_PASSWORD.
-- Client script 117 does the same in every client database. The role is cluster-wide.
-- Backward compatible: the previous API version ignores this role; the previous backup service still
-- runs as the owner.
-- ============================================================================

DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'caratflow_backup') THEN
        -- CONNECTION LIMIT: pg_dump uses one connection; a stolen password can't use up the server's slots.
        CREATE ROLE caratflow_backup NOLOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS
            NOINHERIT CONNECTION LIMIT 3;
    END IF;
EXCEPTION WHEN duplicate_object OR unique_violation THEN
    NULL; -- created meanwhile by a client migration in the same cluster
END $$;

-- PUBLIC has no CONNECT (script 007): grant it by name.
DO $$
BEGIN
    EXECUTE format('GRANT CONNECT ON DATABASE %I TO caratflow_backup', current_database());
END $$;

-- What exists today: every schema (public holds the DbUp journal), its tables and sequences.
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

-- What later migrations create: GLOBAL default privileges (no IN SCHEMA), so a new schema and its tables
-- are covered without an extra line. They hold ONLY for objects created by the role running this script,
-- i.e. the owner login that runs every migration. An object created by another role (a superuser by hand,
-- an extension) is not covered: pg_dump then fails with "permission denied" and the backup stops loudly.
ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO caratflow_backup;
ALTER DEFAULT PRIVILEGES GRANT SELECT ON TABLES TO caratflow_backup;
ALTER DEFAULT PRIVILEGES GRANT SELECT ON SEQUENCES TO caratflow_backup;

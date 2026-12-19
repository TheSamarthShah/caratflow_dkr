-- ============================================================================
-- D17: the running API connects to the control DB as caratflow_app (see client script 111).
-- Only what sign-in, refresh, the lockout, user admin and the message texts use. Clients are created,
-- migrated and their schema version recorded by the CLI (owner login), so control.client is read only.
--
-- No ALTER DEFAULT PRIVILEGES here: a new control table must be granted by hand in its own script,
-- with exactly what the API needs. AppRoleCheck (C#) lists the expected rights per table and refuses
-- to start on a table it does not know or whose grants differ.
-- Backward compatible: the previous API version connects as the owner.
-- ============================================================================

DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'caratflow_app') THEN
        CREATE ROLE caratflow_app NOLOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS;
    END IF;
EXCEPTION WHEN duplicate_object OR unique_violation THEN
    NULL; -- created meanwhile by a client migration in the same cluster
END $$;

DO $$
BEGIN
    EXECUTE format('REVOKE ALL ON DATABASE %I FROM PUBLIC', current_database());
    EXECUTE format('GRANT CONNECT ON DATABASE %I TO caratflow_app', current_database());
END $$;

REVOKE CREATE ON SCHEMA public FROM PUBLIC;

GRANT USAGE ON SCHEMA control, core TO caratflow_app;

-- Clients: read (sign-in, token checks, suspended status). Written only by the CLI.
GRANT SELECT ON control.client TO caratflow_app;
-- Logins: created and changed by user admin and password changes; never deleted (deactivated instead).
GRANT SELECT, INSERT, UPDATE ON control.client_login TO caratflow_app;
-- Refresh sessions and their tokens (D14, S2). Expired sessions are deleted; tokens go with them (FK cascade).
GRANT SELECT, INSERT, UPDATE, DELETE ON control.refresh_session TO caratflow_app;
GRANT SELECT, INSERT, UPDATE ON control.refresh_token TO caratflow_app;
-- Sign-in lockout counters (S1): reset rows are deleted.
GRANT SELECT, INSERT, UPDATE, DELETE ON control.login_throttle TO caratflow_app;
-- Message texts: written only by the seeds.
GRANT SELECT ON core.languages, core.app_messages, core.app_message_translations TO caratflow_app;

-- Identity columns of the tables above.
GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA control TO caratflow_app;

-- DbUp's journal: the API refuses to start while scripts are pending.
GRANT SELECT ON public.schemaversions TO caratflow_app;

-- The API calls no function directly.
REVOKE EXECUTE ON ALL ROUTINES IN SCHEMA control, core FROM PUBLIC;
ALTER DEFAULT PRIVILEGES REVOKE EXECUTE ON ROUTINES FROM PUBLIC;

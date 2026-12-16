-- Schema version per client database, written after every client migration run
-- (API startup, `migrate clients`, `client create`). All nullable: a client that was never
-- migrated by the runner simply has NULLs, and older API versions ignore the columns.
ALTER TABLE control.client
    ADD COLUMN IF NOT EXISTS schema_version        VARCHAR(200),  -- last applied client script, e.g. 101_RowVersion.sql
    ADD COLUMN IF NOT EXISTS migrated_at           TIMESTAMPTZ,   -- when the last run finished (OK or FAILED)
    ADD COLUMN IF NOT EXISTS last_migration_status VARCHAR(10)
        CHECK (last_migration_status IN ('OK', 'FAILED')),
    ADD COLUMN IF NOT EXISTS last_migration_error  TEXT;          -- NULL when the last run was OK

COMMENT ON COLUMN control.client.schema_version IS
    'Last client script in this client''s DbUp journal. On a FAILED run: the last one that succeeded.';

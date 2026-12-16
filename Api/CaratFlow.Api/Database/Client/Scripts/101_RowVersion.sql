-- Numbered 101 so it sorts AFTER 100_AuditTriggerSetup: on a fresh database DbUp runs scripts in
-- name order, and 100 would otherwise overwrite these trigger functions with the old ones.
-- ============================================================================
-- D4: optimistic concurrency on an integer row_version, not updated_at.
-- The audit trigger sets it to 1 on INSERT and OLD + 1 on every UPDATE, whatever the
-- client sent, so it can't be forged or rewound. updated_at stays, for audit only.
-- ============================================================================

-- 1. Add row_version to every table that has the audit columns (= every table with the trigger).
DO $$
DECLARE
    r RECORD;
BEGIN
    FOR r IN
        SELECT c.table_schema, c.table_name
        FROM information_schema.columns c
        JOIN information_schema.tables t
          ON t.table_schema = c.table_schema AND t.table_name = c.table_name
        WHERE t.table_type = 'BASE TABLE'
          AND c.table_schema IN ('core', 'inventory', 'purchase', 'sales', 'labour', 'orders', 'ledger')
          AND c.column_name IN ('created_at', 'created_by', 'updated_at', 'updated_by')
        GROUP BY c.table_schema, c.table_name
        HAVING COUNT(*) = 4
    LOOP
        EXECUTE format(
            'ALTER TABLE %I.%I ADD COLUMN IF NOT EXISTS row_version INTEGER NOT NULL DEFAULT 1',
            r.table_schema, r.table_name);
    END LOOP;
END;
$$;

-- 2. Full audit (created + updated + discontinued) now also maintains row_version.
CREATE OR REPLACE FUNCTION core.apply_full_audit()
RETURNS TRIGGER AS $$
DECLARE
    v_user_id VARCHAR(60);
BEGIN
    v_user_id := NULLIF(current_setting('app.current_user_id', true), '');

    IF TG_OP = 'INSERT' THEN
        NEW.created_at  := NOW();
        NEW.created_by  := COALESCE(NEW.created_by, v_user_id);
        NEW.updated_at  := NOW();
        NEW.updated_by  := COALESCE(NEW.updated_by, v_user_id);
        NEW.row_version := 1;
    ELSIF TG_OP = 'UPDATE' THEN
        NEW.created_at  := OLD.created_at;
        NEW.created_by  := OLD.created_by;
        NEW.updated_at  := NOW();
        NEW.updated_by  := COALESCE(v_user_id, NEW.updated_by);
        NEW.row_version := OLD.row_version + 1;

        IF (OLD.is_active IS TRUE) AND (NEW.is_active IS FALSE) THEN
            NEW.discontinued_at := NOW();
            NEW.discontinued_by := v_user_id;
        ELSIF (OLD.is_active IS FALSE) AND (NEW.is_active IS TRUE) THEN
            NEW.discontinued_at := NULL;
            NEW.discontinued_by := NULL;
        END IF;
    END IF;

    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

-- 3. Basic audit (created + updated) now also maintains row_version.
CREATE OR REPLACE FUNCTION core.apply_basic_audit()
RETURNS TRIGGER AS $$
DECLARE
    v_user_id VARCHAR(60);
BEGIN
    v_user_id := NULLIF(current_setting('app.current_user_id', true), '');

    IF TG_OP = 'INSERT' THEN
        NEW.created_at  := NOW();
        NEW.created_by  := COALESCE(NEW.created_by, v_user_id);
        NEW.updated_at  := NOW();
        NEW.updated_by  := COALESCE(NEW.updated_by, v_user_id);
        NEW.row_version := 1;
    ELSIF TG_OP = 'UPDATE' THEN
        NEW.created_at  := OLD.created_at;
        NEW.created_by  := OLD.created_by;
        NEW.updated_at  := NOW();
        NEW.updated_by  := COALESCE(v_user_id, NEW.updated_by);
        NEW.row_version := OLD.row_version + 1;
    END IF;

    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

-- 4. Attach the trigger only to tables that have all five columns, row_version included
--    (the functions above would fail on a table without it).
CREATE OR REPLACE PROCEDURE core.sync_audit_triggers()
LANGUAGE plpgsql AS $$
DECLARE
    r RECORD;
    has_basic BOOLEAN;
    has_discontinued BOOLEAN;
    trigger_exists BOOLEAN;
    v_trigger_name TEXT := 'trg_auto_audit';
BEGIN
    FOR r IN
        SELECT table_schema, table_name
        FROM information_schema.tables
        WHERE table_type = 'BASE TABLE'
          AND table_schema IN ('core', 'inventory', 'purchase', 'sales', 'labour', 'orders', 'ledger')
    LOOP
        SELECT EXISTS (
            SELECT 1
            FROM pg_trigger t
            JOIN pg_class c ON c.oid = t.tgrelid
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = r.table_schema
              AND c.relname = r.table_name
              AND t.tgname = v_trigger_name
              AND NOT t.tgisinternal
        ) INTO trigger_exists;

        IF trigger_exists THEN CONTINUE; END IF;

        SELECT COUNT(*) = 5 INTO has_basic
        FROM information_schema.columns
        WHERE table_schema = r.table_schema
          AND table_name = r.table_name
          AND column_name IN ('created_at', 'created_by', 'updated_at', 'updated_by', 'row_version');

        IF NOT has_basic THEN CONTINUE; END IF;

        SELECT COUNT(*) = 3 INTO has_discontinued
        FROM information_schema.columns
        WHERE table_schema = r.table_schema
          AND table_name = r.table_name
          AND column_name IN ('is_active', 'discontinued_at', 'discontinued_by');

        IF has_discontinued THEN
            EXECUTE format(
                'CREATE TRIGGER %I BEFORE INSERT OR UPDATE ON %I.%I FOR EACH ROW EXECUTE FUNCTION core.apply_full_audit();',
                v_trigger_name, r.table_schema, r.table_name
            );
        ELSE
            EXECUTE format(
                'CREATE TRIGGER %I BEFORE INSERT OR UPDATE ON %I.%I FOR EACH ROW EXECUTE FUNCTION core.apply_basic_audit();',
                v_trigger_name, r.table_schema, r.table_name
            );
        END IF;
    END LOOP;
END;
$$;

CALL core.sync_audit_triggers();

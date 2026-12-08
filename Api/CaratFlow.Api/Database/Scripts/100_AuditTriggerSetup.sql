-- ============================================================================
-- 1. Reusable Trigger Function: Full Audit (created + updated + discontinued)
-- ============================================================================
CREATE OR REPLACE FUNCTION core.apply_full_audit()
RETURNS TRIGGER AS $$
DECLARE
    v_user_id VARCHAR(60);
BEGIN
    v_user_id := NULLIF(current_setting('app.current_user_id', true), '');

    IF TG_OP = 'INSERT' THEN
        NEW.created_at := NOW();
        NEW.created_by := COALESCE(NEW.created_by, v_user_id);
        NEW.updated_at := NOW();
        NEW.updated_by := COALESCE(NEW.updated_by, v_user_id);
    ELSIF TG_OP = 'UPDATE' THEN
        NEW.created_at := OLD.created_at;
        NEW.created_by := OLD.created_by;
        NEW.updated_at := NOW();
        NEW.updated_by := COALESCE(v_user_id, NEW.updated_by);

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

-- ============================================================================
-- 2. Reusable Trigger Function: Basic Audit (created + updated only)
-- ============================================================================
CREATE OR REPLACE FUNCTION core.apply_basic_audit()
RETURNS TRIGGER AS $$
DECLARE
    v_user_id VARCHAR(60);
BEGIN
    v_user_id := NULLIF(current_setting('app.current_user_id', true), '');

    IF TG_OP = 'INSERT' THEN
        NEW.created_at := NOW();
        NEW.created_by := COALESCE(NEW.created_by, v_user_id);
        NEW.updated_at := NOW();
        NEW.updated_by := COALESCE(NEW.updated_by, v_user_id);
    ELSIF TG_OP = 'UPDATE' THEN
        NEW.created_at := OLD.created_at;
        NEW.created_by := OLD.created_by;
        NEW.updated_at := NOW();
        NEW.updated_by := COALESCE(v_user_id, NEW.updated_by);
    END IF;

    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

-- ============================================================================
-- 3. Reusable Procedure: Attach Triggers to All Matching Tables
-- ============================================================================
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

        SELECT COUNT(*) = 4 INTO has_basic
        FROM information_schema.columns
        WHERE table_schema = r.table_schema
          AND table_name = r.table_name
          AND column_name IN ('created_at', 'created_by', 'updated_at', 'updated_by');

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

-- 4. Attach triggers to all existing tables
CALL core.sync_audit_triggers();
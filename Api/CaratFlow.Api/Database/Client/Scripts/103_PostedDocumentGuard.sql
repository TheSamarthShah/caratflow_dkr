-- ============================================================================
-- D6: posted documents are append-only. BaseRepository refuses first (clean 409 for the UI); these
-- triggers make the rule hold for raw SQL too (psql, reports, a future bug in a hand-written query).
--
-- No document tables exist yet. Billing migrations attach the guard with:
--     CALL core.attach_posted_guard('sales.invoice');                               -- header
--     CALL core.attach_posted_guard('sales.invoice_line', 'sales.invoice', 'invoice_id'); -- lines
--
-- Header contract: id (PK), status ('DRAFT' | 'POSTED' | 'VOID'), void_reason TEXT,
-- voided_at TIMESTAMPTZ, voided_by VARCHAR(60). attach_posted_guard checks these exist.
--
-- Errors use custom SQLSTATEs (class 'CF'), mapped to message codes by the API (PostgresErrorMap):
--     CFP01 DOCUMENT_POSTED        409  posted/void row changed or deleted, or TRUNCATE
--     CFP02 VOID_REASON_REQUIRED   422
--     CFP03 VOID_OWNER_ONLY        403
--
-- LIMIT: a trigger stops ordinary SQL, not the table owner, who can DISABLE TRIGGER. The API still
-- connects as the database owner; a separate non-owner app role is a later hardening task.
-- ============================================================================

-- 1. Header rows: BEFORE UPDATE OR DELETE, FOR EACH ROW.
CREATE OR REPLACE FUNCTION core.guard_posted_document()
RETURNS TRIGGER AS $$
DECLARE
    v_user_id VARCHAR(60) := NULLIF(current_setting('app.current_user_id', true), '');
    -- Columns a void may change. Audit columns are listed because trg_auto_audit fires first
    -- (BEFORE triggers run in name order) and has already moved them.
    v_void_columns TEXT[] := ARRAY['status', 'void_reason', 'voided_at', 'voided_by',
                                   'updated_at', 'updated_by', 'row_version'];
BEGIN
    IF TG_OP = 'DELETE' THEN
        IF OLD.status IN ('POSTED', 'VOID') THEN
            RAISE EXCEPTION 'DOCUMENT_POSTED' USING ERRCODE = 'CFP01',
                DETAIL = format('%s id %s is %s and cannot be deleted.', TG_TABLE_NAME, OLD.id, OLD.status);
        END IF;
        RETURN OLD;
    END IF;

    -- UPDATE
    IF OLD.status = 'VOID' THEN
        RAISE EXCEPTION 'DOCUMENT_POSTED' USING ERRCODE = 'CFP01',
            DETAIL = format('%s id %s is void and cannot change.', TG_TABLE_NAME, OLD.id);
    END IF;

    IF OLD.status = 'POSTED' THEN
        -- The only allowed change to a posted row is the void itself.
        -- to_jsonb(row) - text[] removes those keys, so this compares every OTHER column at once,
        -- including columns added by later migrations.
        IF NEW.status IS DISTINCT FROM 'VOID'
           OR (to_jsonb(OLD) - v_void_columns) IS DISTINCT FROM (to_jsonb(NEW) - v_void_columns) THEN
            RAISE EXCEPTION 'DOCUMENT_POSTED' USING ERRCODE = 'CFP01',
                DETAIL = format('%s id %s is posted: only a void is allowed.', TG_TABLE_NAME, OLD.id);
        END IF;

        IF btrim(COALESCE(NEW.void_reason, '')) = '' THEN
            RAISE EXCEPTION 'VOID_REASON_REQUIRED' USING ERRCODE = 'CFP02';
        END IF;

        IF v_user_id IS NULL OR NOT EXISTS (
            SELECT 1 FROM core.users u
            WHERE u.id = v_user_id AND u.role = 'OWNER' AND u.is_active
        ) THEN
            RAISE EXCEPTION 'VOID_OWNER_ONLY' USING ERRCODE = 'CFP03';
        END IF;

        -- Who and when come from the session, never from the statement.
        NEW.voided_at := NOW();
        NEW.voided_by := v_user_id;
    END IF;

    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

-- 2. Line rows: BEFORE INSERT OR UPDATE OR DELETE, FOR EACH ROW.
--    TG_ARGV[0] = parent table (schema-qualified), TG_ARGV[1] = FK column pointing at parent.id.
CREATE OR REPLACE FUNCTION core.guard_posted_document_line()
RETURNS TRIGGER AS $$
DECLARE
    v_parent_table TEXT := TG_ARGV[0];
    v_fk_column    TEXT := TG_ARGV[1];
    v_parent_ids   TEXT[] := ARRAY[]::TEXT[];
    v_parent_id    TEXT;
    v_status       TEXT;
BEGIN
    -- A line moved between documents touches both: check old and new parent.
    IF TG_OP IN ('UPDATE', 'DELETE') THEN
        v_parent_ids := v_parent_ids || (to_jsonb(OLD) ->> v_fk_column);
    END IF;
    IF TG_OP IN ('INSERT', 'UPDATE') THEN
        v_parent_ids := v_parent_ids || (to_jsonb(NEW) ->> v_fk_column);
    END IF;

    FOREACH v_parent_id IN ARRAY v_parent_ids LOOP
        CONTINUE WHEN v_parent_id IS NULL;

        -- FOR SHARE: posting the header takes a row lock that conflicts with this one, so a line can't
        -- slip into a document between our check and a concurrent "post" committing.
        EXECUTE format('SELECT status FROM %s WHERE id = $1::bigint FOR SHARE', v_parent_table)
            INTO v_status
            USING v_parent_id;

        -- Parent gone (draft header being deleted with ON DELETE CASCADE): nothing to protect.
        IF v_status IN ('POSTED', 'VOID') THEN
            RAISE EXCEPTION 'DOCUMENT_POSTED' USING ERRCODE = 'CFP01',
                DETAIL = format('%s id %s is %s: its lines cannot change.', v_parent_table, v_parent_id, v_status);
        END IF;
    END LOOP;

    RETURN CASE WHEN TG_OP = 'DELETE' THEN OLD ELSE NEW END;
END;
$$ LANGUAGE plpgsql;

-- 3. TRUNCATE skips row triggers entirely, so document tables refuse it outright.
CREATE OR REPLACE FUNCTION core.guard_document_truncate()
RETURNS TRIGGER AS $$
BEGIN
    RAISE EXCEPTION 'DOCUMENT_POSTED' USING ERRCODE = 'CFP01',
        DETAIL = format('%s.%s is a document table and cannot be truncated.', TG_TABLE_SCHEMA, TG_TABLE_NAME);
END;
$$ LANGUAGE plpgsql;

-- 4. Attach the guard. Idempotent: re-running replaces the triggers.
CREATE OR REPLACE PROCEDURE core.attach_posted_guard(
    p_table     REGCLASS,
    p_parent    REGCLASS DEFAULT NULL,
    p_fk_column TEXT     DEFAULT NULL)
LANGUAGE plpgsql AS $$
DECLARE
    v_missing TEXT;
BEGIN
    IF p_parent IS NULL THEN
        SELECT string_agg(req.col, ', ') INTO v_missing
        FROM unnest(ARRAY['id', 'status', 'void_reason', 'voided_at', 'voided_by']) AS req(col)
        WHERE NOT EXISTS (
            SELECT 1 FROM pg_attribute a
            WHERE a.attrelid = p_table AND a.attname = req.col AND a.attnum > 0 AND NOT a.attisdropped);

        IF v_missing IS NOT NULL THEN
            RAISE EXCEPTION 'attach_posted_guard: % is missing column(s) %', p_table, v_missing;
        END IF;

        EXECUTE format('DROP TRIGGER IF EXISTS trg_posted_guard ON %s', p_table);
        EXECUTE format(
            'CREATE TRIGGER trg_posted_guard BEFORE UPDATE OR DELETE ON %s
             FOR EACH ROW EXECUTE FUNCTION core.guard_posted_document()', p_table);
    ELSE
        IF p_fk_column IS NULL OR NOT EXISTS (
            SELECT 1 FROM pg_attribute a
            WHERE a.attrelid = p_table AND a.attname = p_fk_column AND a.attnum > 0 AND NOT a.attisdropped) THEN
            RAISE EXCEPTION 'attach_posted_guard: % has no column %', p_table, COALESCE(p_fk_column, '(null)');
        END IF;

        EXECUTE format('DROP TRIGGER IF EXISTS trg_posted_guard ON %s', p_table);
        -- %L quotes the arguments as literals; regclass::text is already schema-qualified and quoted.
        EXECUTE format(
            'CREATE TRIGGER trg_posted_guard BEFORE INSERT OR UPDATE OR DELETE ON %s
             FOR EACH ROW EXECUTE FUNCTION core.guard_posted_document_line(%L, %L)',
            p_table, p_parent::TEXT, p_fk_column);
    END IF;

    EXECUTE format('DROP TRIGGER IF EXISTS trg_posted_guard_truncate ON %s', p_table);
    EXECUTE format(
        'CREATE TRIGGER trg_posted_guard_truncate BEFORE TRUNCATE ON %s
         FOR EACH STATEMENT EXECUTE FUNCTION core.guard_document_truncate()', p_table);
END;
$$;

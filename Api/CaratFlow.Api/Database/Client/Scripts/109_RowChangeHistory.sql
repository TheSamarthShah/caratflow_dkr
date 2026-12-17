-- ============================================================================
-- D15: row change history. Who changed what, from which value to which.
--
-- core.apply_*_audit (100/101) keeps only created_by / updated_by, so old values were lost. This adds ONE
-- append-only table, audit.row_change, filled by an AFTER row trigger: raw SQL (psql, a hand-written query)
-- is recorded exactly like a save through the API. The history row is written in the same transaction as
-- the change, so a rolled-back save leaves no history.
--
-- New tables get it with one line in their migration:
--     CALL audit.attach_row_history('core.some_table');
--     CALL audit.attach_row_history('core.users', p_hidden => ARRAY['tokens_valid_after']);
--
-- Errors (class 'CF', mapped to message codes by the API in PostgresErrorMap):
--     CFH01 HISTORY_APPEND_ONLY       409  UPDATE, DELETE or TRUNCATE on audit.row_change
--     CFH02 HISTORY_TRUNCATE_REFUSED  409  TRUNCATE on a table with history (it would skip the row trigger)
--
-- LIMIT (as in 103 and 107): triggers stop ordinary SQL, not the table owner, who can DISABLE TRIGGER or drop
-- the table, nor a superuser (session_replication_role = replica skips triggers). The API still connects as
-- the database owner; a non-owner role for the API (caratflow_app) is proposed in D15, not built yet.
--
-- Backward compatible: a new table and new triggers only. The previous API version keeps working; its saves
-- are simply recorded too.
-- ============================================================================

-- 1. The history. Not given the audit columns (created_at/by, row_version...): it IS the audit trail, rows are
--    never updated, and the audit schema is outside core.sync_audit_triggers on purpose.
CREATE TABLE audit.row_change (
    id          BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    table_name  TEXT        NOT NULL,                       -- schema-qualified: 'core.parties'
    row_key     TEXT        NOT NULL,                       -- primary key as text (users.id is text); 'a,b' if composite
    operation   TEXT        NOT NULL CHECK (operation IN ('INSERT', 'UPDATE', 'DELETE')),
    -- Changed columns only: {"col": {"old": .., "new": ..}}. INSERT has only "new", DELETE only "old".
    -- A hidden column (PAN, password hash) is only ever {"col": {"changed": true}}: its value is never stored.
    changes     JSONB       NOT NULL,
    user_id     VARCHAR(60),                                -- app.current_user_id; NULL = system change (no app user)
    branch_id   BIGINT,                                     -- app.current_branch_id
    db_role     TEXT        NOT NULL DEFAULT session_user,  -- the database login: shows who ran raw SQL
    changed_at  TIMESTAMPTZ NOT NULL DEFAULT now(),         -- transaction start: one save = one time
    -- xid8 has no cast to BIGINT; via text it fits (a 64-bit counter that never wraps). Groups one save.
    tx_id       BIGINT      NOT NULL DEFAULT (pg_current_xact_id()::text::bigint)
);
-- No foreign keys on user_id / branch_id: history must never block (or be blocked by) a change elsewhere.

COMMENT ON TABLE audit.row_change IS
    'Append-only change history (D15), filled by audit.record_row_change. Never updated or deleted.';

CREATE INDEX idx_audit_row_change_record ON audit.row_change (table_name, row_key, changed_at DESC);
CREATE INDEX idx_audit_row_change_time   ON audit.row_change (changed_at DESC);
CREATE INDEX idx_audit_row_change_user   ON audit.row_change (user_id, changed_at DESC);

-- 2. The recording trigger: AFTER INSERT OR UPDATE OR DELETE, FOR EACH ROW.
--    AFTER, so it sees the row as stored, after every BEFORE trigger (trg_auto_audit, trg_posted_guard) ran.
--    TG_ARGV[0] = primary-key columns, [1] = extra hidden columns, [2] = extra skipped columns (text[] literals).
--
--    SECURITY DEFINER: runs with the function owner's rights, so a future non-owner API role needs no INSERT
--    right on audit.row_change (it could then never write a fake history row by hand). search_path is pinned,
--    as always for SECURITY DEFINER, so nobody can shadow a function or table it uses.
CREATE OR REPLACE FUNCTION audit.record_row_change()
RETURNS TRIGGER
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = pg_catalog, pg_temp
AS $$
DECLARE
    v_key_cols TEXT[] := TG_ARGV[0]::TEXT[];
    -- Never stored, only "changed": secrets on any table, plus the table's own extras. The name pattern is a
    -- safety net for a new secret column nobody remembered to list.
    v_hidden   TEXT[] := ARRAY['pan_enc', 'pan_hmac', 'password_hash'] || TG_ARGV[1]::TEXT[];
    -- Not recorded at all: noise the history row already says (who, when) or that changes on every save.
    v_skip     TEXT[] := ARRAY['created_at', 'created_by', 'updated_at', 'updated_by', 'row_version'] || TG_ARGV[2]::TEXT[];
    v_old      JSONB;
    v_new      JSONB;
    v_row      JSONB;
    v_changes  JSONB;
    v_key      TEXT;
BEGIN
    IF TG_OP <> 'INSERT' THEN v_old := to_jsonb(OLD); END IF;
    IF TG_OP <> 'DELETE' THEN v_new := to_jsonb(NEW); END IF;
    v_row := COALESCE(v_new, v_old);

    SELECT jsonb_object_agg(
               c.col,
               CASE
                   WHEN c.col = ANY (v_hidden) OR c.col ~ '(_enc|_hmac|_hash)$' OR c.col ~ '(password|secret|token)'
                       THEN jsonb_build_object('changed', true)
                   WHEN TG_OP = 'INSERT' THEN jsonb_build_object('new', c.new_value)
                   WHEN TG_OP = 'DELETE' THEN jsonb_build_object('old', c.old_value)
                   ELSE jsonb_build_object('old', c.old_value, 'new', c.new_value)
               END)
    INTO v_changes
    FROM (
        SELECT k AS col, v_old -> k AS old_value, v_new -> k AS new_value
        FROM jsonb_object_keys(v_row) AS k
    ) c
    WHERE NOT (c.col = ANY (v_skip))
      AND CASE TG_OP
              -- jsonb equality compares numbers by value (1.5 = 1.50), so a re-saved amount is no change.
              WHEN 'UPDATE' THEN c.old_value IS DISTINCT FROM c.new_value
              WHEN 'INSERT' THEN c.new_value <> 'null'::jsonb
              ELSE               c.old_value <> 'null'::jsonb
          END;

    -- An UPDATE that moved only skipped columns (a save with nothing changed) is not a change.
    IF TG_OP = 'UPDATE' AND v_changes IS NULL THEN
        RETURN NULL;
    END IF;

    SELECT string_agg(v_row ->> k.col, ',' ORDER BY k.ord) INTO v_key
    FROM unnest(v_key_cols) WITH ORDINALITY AS k(col, ord);

    INSERT INTO audit.row_change (table_name, row_key, operation, changes, user_id, branch_id, db_role)
    VALUES (
        TG_TABLE_SCHEMA || '.' || TG_TABLE_NAME,
        v_key,
        TG_OP,
        COALESCE(v_changes, '{}'::jsonb),
        -- Not set (CLI, psql, a background job): recorded as a system change, never dropped.
        NULLIF(current_setting('app.current_user_id', true), ''),
        NULLIF(current_setting('app.current_branch_id', true), '')::BIGINT,
        session_user);

    RETURN NULL; -- the return value of an AFTER trigger is ignored
END;
$$;

-- 3. The history refuses every change to itself.
CREATE OR REPLACE FUNCTION audit.guard_row_change()
RETURNS TRIGGER
LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'HISTORY_APPEND_ONLY' USING ERRCODE = 'CFH01',
        DETAIL = format('%s.%s is append-only: %s is not allowed.', TG_TABLE_SCHEMA, TG_TABLE_NAME, TG_OP);
END;
$$;

CREATE TRIGGER trg_row_change_append_only
    BEFORE UPDATE OR DELETE ON audit.row_change
    FOR EACH ROW EXECUTE FUNCTION audit.guard_row_change();

-- TRUNCATE skips row triggers, so it gets its own statement trigger.
CREATE TRIGGER trg_row_change_no_truncate
    BEFORE TRUNCATE ON audit.row_change
    FOR EACH STATEMENT EXECUTE FUNCTION audit.guard_row_change();

-- No-op for the owner (owners keep every right); documents intent and holds for any role added later.
REVOKE UPDATE, DELETE, TRUNCATE ON audit.row_change FROM PUBLIC;

-- 4. A table with history refuses TRUNCATE: it would remove every row without firing the row trigger, and a
--    "truncated" note could not hold the lost values.
CREATE OR REPLACE FUNCTION audit.refuse_truncate()
RETURNS TRIGGER
LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'HISTORY_TRUNCATE_REFUSED' USING ERRCODE = 'CFH02',
        DETAIL = format('%s.%s keeps a change history and cannot be truncated.', TG_TABLE_SCHEMA, TG_TABLE_NAME);
END;
$$;

-- 5. Attach the history to a table. Idempotent: re-running replaces the triggers (and picks up a changed
--    primary key, which is read now and passed to the trigger).
--    p_hidden: columns stored only as {"changed": true}. p_skip: columns not recorded at all.
--    Both are checked against the table, so a typo can't silently leave a secret column recorded.
CREATE OR REPLACE PROCEDURE audit.attach_row_history(
    p_table  REGCLASS,
    p_hidden TEXT[] DEFAULT '{}',
    p_skip   TEXT[] DEFAULT '{}')
LANGUAGE plpgsql AS $$
DECLARE
    v_keys    TEXT[];
    v_unknown TEXT;
BEGIN
    -- indkey (int2vector) lists the key's columns in key order.
    SELECT array_agg(a.attname::TEXT ORDER BY k.ord) INTO v_keys
    FROM pg_index i
    CROSS JOIN LATERAL unnest(i.indkey::INT2[]) WITH ORDINALITY AS k(attnum, ord)
    JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum
    WHERE i.indrelid = p_table AND i.indisprimary;

    IF v_keys IS NULL THEN
        RAISE EXCEPTION 'attach_row_history: % has no primary key', p_table;
    END IF;

    SELECT string_agg(c.col, ', ') INTO v_unknown
    FROM unnest(p_hidden || p_skip) AS c(col)
    WHERE NOT EXISTS (
        SELECT 1 FROM pg_attribute a
        WHERE a.attrelid = p_table AND a.attname = c.col AND a.attnum > 0 AND NOT a.attisdropped);

    IF v_unknown IS NOT NULL THEN
        RAISE EXCEPTION 'attach_row_history: % has no column(s) %', p_table, v_unknown;
    END IF;

    EXECUTE format('DROP TRIGGER IF EXISTS trg_row_history ON %s', p_table);
    -- %L quotes the arrays as text literals; the trigger casts them back with ::TEXT[].
    EXECUTE format(
        'CREATE TRIGGER trg_row_history AFTER INSERT OR UPDATE OR DELETE ON %s
         FOR EACH ROW EXECUTE FUNCTION audit.record_row_change(%L, %L, %L)',
        p_table, v_keys::TEXT, p_hidden::TEXT, p_skip::TEXT);

    EXECUTE format('DROP TRIGGER IF EXISTS trg_row_history_truncate ON %s', p_table);
    EXECUTE format(
        'CREATE TRIGGER trg_row_history_truncate BEFORE TRUNCATE ON %s
         FOR EACH STATEMENT EXECUTE FUNCTION audit.refuse_truncate()', p_table);
END;
$$;

-- 6. Masters with history. Not attached:
--    - core.daily_rates: add-only already (107 refuses UPDATE, DELETE and TRUNCATE) and each row keeps
--      created_by, created_at and branch_id, so the table is its own history.
--    - core.app_messages, core.app_message_translations, core.languages: texts, not business data.
CALL audit.attach_row_history('core.branches');
-- tokens_valid_after moves only on a password change or reset (S2): stored as "changed", so the history shows
-- who reset whose password without any token detail. password_hash is hidden on every table.
CALL audit.attach_row_history('core.users', p_hidden => ARRAY['tokens_valid_after']);
CALL audit.attach_row_history('core.parties');
CALL audit.attach_row_history('core.metal_purities');
CALL audit.attach_row_history('core.units');
CALL audit.attach_row_history('core.tax_rules');
CALL audit.attach_row_history('core.system_settings');

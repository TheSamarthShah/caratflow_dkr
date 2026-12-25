-- ============================================================================
-- Stock import (D25): one row per CSV file that was imported: who, which file, when, how many pieces, in which branch.
-- Its pieces are ordinary tags. Each tag's ENTRY movement names the import (ref_doc_type 'stock.import', ref_doc_id), so
-- "which tags came from it" needs no second table and is as append-only as the ledger itself (110).
--
-- What the database guarantees here:
--     1. the same file (the same rows, in any order, under any name) is imported once: UNIQUE content_hash;
--     2. a repeated request is the same import: UNIQUE import_key (the browser makes one per check);
--     3. an import never changes and is never deleted (CFS10);
--     4. at COMMIT it has exactly as many ENTRY movements as it says, all in its branch (CFS11).
--
-- Not attached to the change history (D15): it never changes, so it is its own history. The tags are attached (110).
-- Backward compatible (AGENTS.md): a new table and an index only.
-- LIMIT (as in 103 / 109 / 110 / 118): the owner login can still DISABLE TRIGGER; caratflow_app can't (D17).
-- ============================================================================

CREATE TABLE inventory.stock_import (
    id           BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY, -- also its number ("Import 3"): a label, gaps are fine
    import_key   UUID         NOT NULL CONSTRAINT ux_stock_import_key UNIQUE,
    branch_id    BIGINT       NOT NULL REFERENCES core.branches(id),
    file_name    VARCHAR(200) NOT NULL,
    -- SHA-256 of the rows as read (StockImportFile.ContentHash): not of the bytes, so saving again in Excel changes nothing.
    -- Unique for the whole client, not per branch: the same pieces can't lie in two shops.
    content_hash CHAR(64)     NOT NULL CONSTRAINT ux_stock_import_content UNIQUE CHECK (content_hash ~ '^[0-9a-f]{64}$'),
    pieces       INTEGER      NOT NULL CHECK (pieces > 0),
    created_at   TIMESTAMPTZ  NOT NULL DEFAULT clock_timestamp(),
    created_by   VARCHAR(60)  NOT NULL REFERENCES core.users(id)
                              DEFAULT NULLIF(current_setting('app.current_user_id', true), '')
);

CREATE INDEX idx_stock_import_branch ON inventory.stock_import (branch_id, id DESC);
-- A partial index: only the movements of imports are in it, so every other stock change costs nothing more.
CREATE INDEX idx_stock_movement_import ON inventory.stock_movement (ref_doc_id) WHERE ref_doc_type = 'stock.import';

CREATE OR REPLACE FUNCTION inventory.guard_stock_import()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'STOCK_IMPORT_APPEND_ONLY' USING ERRCODE = 'CFS10',
        DETAIL = format('%s.%s is append-only: %s is not allowed.', TG_TABLE_SCHEMA, TG_TABLE_NAME, TG_OP);
END;
$$;

CREATE TRIGGER trg_stock_import_append_only
    BEFORE UPDATE OR DELETE ON inventory.stock_import
    FOR EACH ROW EXECUTE FUNCTION inventory.guard_stock_import();
CREATE TRIGGER trg_stock_import_no_truncate
    BEFORE TRUNCATE ON inventory.stock_import
    FOR EACH STATEMENT EXECUTE FUNCTION inventory.guard_stock_import();

-- DEFERRABLE INITIALLY DEFERRED: runs at COMMIT, once per import, when all its movements are written.
CREATE OR REPLACE FUNCTION inventory.check_stock_import()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
DECLARE
    v_all BIGINT; v_right BIGINT;
BEGIN
    SELECT count(*), count(DISTINCT m.tag_id) FILTER (WHERE m.movement_type = 'ENTRY' AND m.to_branch_id = NEW.branch_id)
      INTO v_all, v_right
      FROM inventory.stock_movement m WHERE m.ref_doc_type = 'stock.import' AND m.ref_doc_id = NEW.id;
    IF v_all <> NEW.pieces OR v_right <> NEW.pieces THEN
        RAISE EXCEPTION 'STOCK_IMPORT_INCOMPLETE' USING ERRCODE = 'CFS11',
            DETAIL = format('import %s says %s pieces, but has %s movements (%s right).', NEW.id, NEW.pieces, v_all, v_right);
    END IF;
    RETURN NULL;
END;
$$;

CREATE CONSTRAINT TRIGGER trg_stock_import_complete
    AFTER INSERT ON inventory.stock_import
    DEFERRABLE INITIALLY DEFERRED
    FOR EACH ROW EXECUTE FUNCTION inventory.check_stock_import();

-- D17: the default privileges gave the app full DML; take back what this table never needs. AppRoleCheck lists the same.
REVOKE UPDATE, DELETE ON inventory.stock_import FROM caratflow_app;

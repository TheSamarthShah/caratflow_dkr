-- ============================================================================
-- Labels for tagged pieces (D26): who printed how many, and what the shop's label looks like.
--
--     inventory.tag_label_print    one row each time the print of a piece's label was OPENED. The browser can't tell whether
--                                  paper came out (as sales.invoice_print, migration 115), so a cancelled dialog or a lost
--                                  answer counts too. Why it is stored: a second label of a piece that is gone can be scanned
--                                  in a stock count (D20) and make it look found.
--     inventory.tag_label_setting  per branch: the label's size and printable parts, and the short shop name.
--     inventory.stock_count_piece  three new columns: how often its label had been printed when the count ENDED. Copied there
--                                  by the closing, so a closed count never changes, whatever is printed later.
--
-- tag_label_print is append-only twice over: caratflow_app has SELECT and INSERT only, and a trigger refuses UPDATE, DELETE
-- and TRUNCATE for every login (CFS10). Its rows are their own history. No branch_id: the piece has one, and its count of
-- labels goes with it when it moves.
--
-- The API takes copy_no under the tag's row lock (TagLabelService); the primary key is the backstop.
--
-- What stood on the label is stored too. row_version alone can't say whether the label is out of date: it also moves when
-- the cost, the remarks or the status change, and none of these is on the label.
--
-- Backward compatible (AGENTS.md): new tables, and nullable columns the previous version never writes or reads.
-- ============================================================================

-- 1. The prints.
CREATE TABLE inventory.tag_label_print (
    tag_id      BIGINT         NOT NULL REFERENCES inventory.tag(id),
    copy_no     INT            NOT NULL CHECK (copy_no >= 1),
    -- clock_timestamp(), not NOW(): NOW() is when the transaction began, which is before it waited for the tag's lock.
    printed_at  TIMESTAMPTZ    NOT NULL DEFAULT clock_timestamp(),
    printed_by  VARCHAR(60)    NOT NULL REFERENCES core.users(id)
                               DEFAULT NULLIF(current_setting('app.current_user_id', true), ''),
    row_version INTEGER        NOT NULL,        -- the tag's, when it was printed
    purity_code VARCHAR(20)    NOT NULL,
    gross_wt    NUMERIC(12, 3) NOT NULL,
    stone_wt    NUMERIC(12, 3) NOT NULL,
    net_wt      NUMERIC(12, 3) NOT NULL,
    huids       TEXT           NOT NULL,        -- 'ABC123, DEF456', '' for none
    PRIMARY KEY (tag_id, copy_no)
);

CREATE OR REPLACE FUNCTION inventory.guard_tag_label_print()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'LABEL_PRINT_APPEND_ONLY' USING ERRCODE = 'CFS10',
        DETAIL = format('%s.%s is append-only: %s is not allowed.', TG_TABLE_SCHEMA, TG_TABLE_NAME, TG_OP);
END;
$$;
CREATE TRIGGER trg_tag_label_print_append_only
    BEFORE UPDATE OR DELETE ON inventory.tag_label_print
    FOR EACH ROW EXECUTE FUNCTION inventory.guard_tag_label_print();
CREATE TRIGGER trg_tag_label_print_no_truncate
    BEFORE TRUNCATE ON inventory.tag_label_print
    FOR EACH STATEMENT EXECUTE FUNCTION inventory.guard_tag_label_print();

-- 2. The label. All measures in millimetres from the label's top left corner. No row: the 81 x 12 preset.
CREATE TABLE inventory.tag_label_setting (
    branch_id    BIGINT        PRIMARY KEY REFERENCES core.branches(id),
    preset       VARCHAR(10)   NOT NULL CHECK (preset IN ('100X15', '81X12', '66X10', 'OWN')),
    width_mm     NUMERIC(5, 1) NOT NULL CHECK (width_mm BETWEEN 20 AND 120),
    height_mm    NUMERIC(5, 1) NOT NULL CHECK (height_mm BETWEEN 8 AND 80),
    gap_mm       NUMERIC(5, 1) NOT NULL CHECK (gap_mm BETWEEN 0 AND 20), -- for the printer driver; never part of the page
    part1_x      NUMERIC(5, 1) NOT NULL CHECK (part1_x >= 0),
    part1_y      NUMERIC(5, 1) NOT NULL CHECK (part1_y >= 0),
    part1_w      NUMERIC(5, 1) NOT NULL CHECK (part1_w >= 18),
    part1_h      NUMERIC(5, 1) NOT NULL CHECK (part1_h >= 8),
    part2_x      NUMERIC(5, 1) NOT NULL CHECK (part2_x >= 0),
    part2_y      NUMERIC(5, 1) NOT NULL CHECK (part2_y >= 0),
    part2_w      NUMERIC(5, 1) NOT NULL CHECK (part2_w >= 12),
    part2_h      NUMERIC(5, 1) NOT NULL CHECK (part2_h >= 8),
    part2_turned BOOLEAN       NOT NULL DEFAULT FALSE,  -- upside down: for a tag that folds over its long edge
    shop_name    VARCHAR(24),                           -- NULL: the branch's name
    created_at   TIMESTAMPTZ   NOT NULL DEFAULT NOW(),
    created_by   VARCHAR(60)   REFERENCES core.users(id),
    updated_at   TIMESTAMPTZ   NOT NULL DEFAULT NOW(),
    updated_by   VARCHAR(60)   REFERENCES core.users(id),
    row_version  INTEGER       NOT NULL DEFAULT 1,
    CONSTRAINT ck_label_part1 CHECK (part1_x + part1_w <= width_mm AND part1_y + part1_h <= height_mm),
    CONSTRAINT ck_label_part2 CHECK (part2_x + part2_w <= width_mm AND part2_y + part2_h <= height_mm)
);

-- 3. The count's result. NULL: another branch's piece, an unknown code, or a count ended before this script.
ALTER TABLE inventory.stock_count_piece
    ADD COLUMN label_prints  INT,
    ADD COLUMN label_last_at TIMESTAMPTZ,
    ADD COLUMN label_last_by VARCHAR(60);

-- 4. Audit columns and change history of the settings.
CALL core.sync_audit_triggers();
CALL audit.attach_row_history('inventory.tag_label_setting');

-- 5. D17: the default privileges gave the app full DML. AppRoleCheck lists the same rights.
REVOKE UPDATE, DELETE ON inventory.tag_label_print FROM caratflow_app;
REVOKE DELETE ON inventory.tag_label_setting FROM caratflow_app;

-- ============================================================================
-- Stock counts (D20): staff scan every piece in the shop; closing the count stores what is missing and what should not
-- be there. A count changes NO stock: a missing piece is removed later by hand, with the existing Remove and a reason.
--
-- What the database guarantees here:
--     1. one OPEN count per branch (partial unique index), also when two people start one at the same moment;
--     2. a count goes OPEN -> CLOSED or OPEN -> CANCELLED once, and never changes after that; never deleted (CFS06);
--     3. scans are accepted only while the count is OPEN; the trigger takes a SHARED lock on the count, closing takes the
--        exclusive one, so a scan is either in the result or refused, never lost in between (CFS07);
--     4. scans, start list and result are append-only for every login (CFS08);
--     5. the start list is written only by the transaction that starts the count, the result only by the one that ends
--        it (CFS09);
--     6. a code counts once per count, also when two PCs scan it at the same moment (partial unique index).
--
-- Not attached to the change history (D15): stock_count_start, _scan and _piece never change, so they are their own
-- history. stock_count itself is attached: who closed or cancelled it, when and why.
--
-- NO FOREIGN KEY to inventory.tag on purpose. Its check would take a KEY SHARE lock on every tag in stock when a count
-- starts or closes, and a tag edit, transfer or removal (SELECT .. FOR UPDATE) would wait for it, and the count for them.
-- The ids are copied from inventory.tag by INSERT .. SELECT, and a tag is never deleted (guard_tag, 110), so nothing can
-- dangle.
--
-- Backward compatible (AGENTS.md): new tables only.
-- LIMIT (as in 103 / 109 / 110 / 118): the owner login can still DISABLE TRIGGER; caratflow_app can't (D17).
-- ============================================================================

-- 1. The count.
CREATE TABLE inventory.stock_count (
    id            BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY, -- also its number ("Stock count 12"): a label, gaps are fine
    branch_id     BIGINT       NOT NULL REFERENCES core.branches(id),
    category_id   BIGINT       REFERENCES inventory.item_category(id), -- NULL: the whole branch
    status        VARCHAR(10)  NOT NULL DEFAULT 'OPEN' CHECK (status IN ('OPEN', 'CLOSED', 'CANCELLED')),
    started_on    DATE         NOT NULL,                           -- Indian day, from the API
    started_at    TIMESTAMPTZ  NOT NULL DEFAULT clock_timestamp(),
    started_by    VARCHAR(60)  NOT NULL REFERENCES core.users(id)
                               DEFAULT NULLIF(current_setting('app.current_user_id', true), ''),
    ended_on      DATE,
    ended_at      TIMESTAMPTZ,                                     -- both set by the guard below
    ended_by      VARCHAR(60)  REFERENCES core.users(id),
    cancel_reason VARCHAR(200),
    created_at    TIMESTAMPTZ  NOT NULL DEFAULT NOW(),
    created_by    VARCHAR(60)  REFERENCES core.users(id),
    updated_at    TIMESTAMPTZ  NOT NULL DEFAULT NOW(),
    updated_by    VARCHAR(60)  REFERENCES core.users(id),
    row_version   INTEGER      NOT NULL DEFAULT 1,
    CONSTRAINT ck_stock_count_ended CHECK (
        CASE status WHEN 'OPEN' THEN ended_on IS NULL AND ended_at IS NULL AND ended_by IS NULL
                    ELSE ended_on IS NOT NULL AND ended_at IS NOT NULL AND ended_by IS NOT NULL END),
    CONSTRAINT ck_stock_count_cancel CHECK ((status = 'CANCELLED') = (btrim(COALESCE(cancel_reason, '')) <> ''))
);

-- One open count per branch: "which count does this scan belong to?" must never be a question.
CREATE UNIQUE INDEX ux_stock_count_open ON inventory.stock_count (branch_id) WHERE status = 'OPEN';
CREATE INDEX idx_stock_count_branch ON inventory.stock_count (branch_id, id DESC);

CREATE OR REPLACE FUNCTION inventory.guard_stock_count()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
DECLARE
    -- What ending a count may change. Everything else (branch, category, who started it and when) is fixed.
    v_end TEXT[] := ARRAY['status', 'ended_on', 'ended_at', 'ended_by', 'cancel_reason', 'updated_at', 'updated_by', 'row_version'];
BEGIN
    IF TG_OP = 'UPDATE' AND OLD.status = 'OPEN' AND NEW.status IN ('CLOSED', 'CANCELLED')
       AND (to_jsonb(OLD) - v_end) = (to_jsonb(NEW) - v_end) THEN
        -- clock_timestamp(), not NOW(): NOW() is when the transaction began, before it waited for the last scans.
        NEW.ended_at := clock_timestamp();
        NEW.ended_by := NULLIF(current_setting('app.current_user_id', true), '');
        RETURN NEW;
    END IF;
    RAISE EXCEPTION 'STOCK_COUNT_FINAL' USING ERRCODE = 'CFS06',
        DETAIL = format('stock count %s is %s: %s is not allowed.', OLD.id, OLD.status, TG_OP);
END;
$$;

CREATE TRIGGER trg_stock_count_guard
    BEFORE UPDATE OR DELETE ON inventory.stock_count
    FOR EACH ROW EXECUTE FUNCTION inventory.guard_stock_count();

-- 2. The start list: every piece in stock when the count started, written by ONE statement, i.e. one snapshot.
--    last_movement_id = its latest movement then (StockCountSql.LatestMovement; NULL: it has none). At closing, another id
--    means the piece moved during the count. Ids, not times: stock_movement.created_at is when the transaction BEGAN, so a
--    sale that began before the count and committed after it would look older than the count. For ONE tag the ids are in
--    commit order, because every movement is written under that tag's row lock (TagStockService, TagService, void).
CREATE TABLE inventory.stock_count_start (
    count_id         BIGINT NOT NULL REFERENCES inventory.stock_count(id),
    tag_id           BIGINT NOT NULL,
    last_movement_id BIGINT,
    PRIMARY KEY (count_id, tag_id)
);

-- 3. The scans, every one of them: also repeats, codes nobody knows, and pieces of other branches.
CREATE TABLE inventory.stock_count_scan (
    id         BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    count_id   BIGINT       NOT NULL REFERENCES inventory.stock_count(id),
    -- Made by the browser for each scan: one sent again after a lost answer is the same scan.
    scan_key   UUID         NOT NULL,
    code_read  VARCHAR(40)  NOT NULL,                  -- as read, cut
    -- Trimmed and upper case (C# StockCountCodes): rg00042 and RG00042 are one piece. Longer than a tag number: unknown.
    code       VARCHAR(40)  NOT NULL CHECK (code <> '' AND code = btrim(code) AND code !~ '[a-z]'),
    tag_id     BIGINT,                                 -- NULL: no tag has this code
    -- What was true at that moment, for the screen. The result is worked out again at closing.
    answer     VARCHAR(20)  NOT NULL CHECK (answer IN ('FOUND', 'SOLD', 'REMOVED', 'OTHER_BRANCH', 'OTHER_CATEGORY', 'UNKNOWN')),
    is_repeat  BOOLEAN      NOT NULL DEFAULT FALSE,    -- this code was scanned before in this count
    typed      BOOLEAN      NOT NULL,                  -- a hint from the browser: the keys came too slowly for a scanner
    -- When it was read: created_at minus the time it waited on a PC without a connection.
    read_at    TIMESTAMPTZ  NOT NULL,
    created_at TIMESTAMPTZ  NOT NULL DEFAULT clock_timestamp(),
    created_by VARCHAR(60)  NOT NULL REFERENCES core.users(id)
                            DEFAULT NULLIF(current_setting('app.current_user_id', true), ''),
    CONSTRAINT ux_stock_count_scan_key UNIQUE (count_id, scan_key)
);

-- The same piece counts once. Two PCs at the same moment: the second insert waits for the first and then finds this.
CREATE UNIQUE INDEX ux_stock_count_scan_code ON inventory.stock_count_scan (count_id, code) WHERE NOT is_repeat;

CREATE OR REPLACE FUNCTION inventory.stock_count_scan_open()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
DECLARE
    v_status TEXT;
BEGIN
    -- FOR SHARE: many scans at once, but none while the count is being closed (FOR UPDATE); a scan that waited here reads
    -- the status again afterwards. Not FOR KEY SHARE: closing's UPDATE would not wait for that one.
    SELECT status INTO v_status FROM inventory.stock_count WHERE id = NEW.count_id FOR SHARE;
    IF v_status IS DISTINCT FROM 'OPEN' THEN
        RAISE EXCEPTION 'STOCK_COUNT_NOT_OPEN' USING ERRCODE = 'CFS07',
            DETAIL = format('stock count %s is %s: no more scans.', NEW.count_id, COALESCE(v_status, 'missing'));
    END IF;
    RETURN NEW;
END;
$$;

CREATE TRIGGER trg_stock_count_scan_open
    BEFORE INSERT ON inventory.stock_count_scan
    FOR EACH ROW EXECUTE FUNCTION inventory.stock_count_scan_open();

-- 4. The result: one row per piece (or unknown code). Names and weights are copied, so a later edit changes nothing here.
--    Totals are not stored: they are sums of these rows, which never change.
CREATE TABLE inventory.stock_count_piece (
    id               BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    count_id         BIGINT         NOT NULL REFERENCES inventory.stock_count(id),
    code             VARCHAR(40)    NOT NULL,          -- the tag number, or the unknown code
    outcome          VARCHAR(10)    NOT NULL CHECK (outcome IN ('FOUND', 'MISSING', 'TO_CHECK', 'LEFT', 'UNEXPECTED')),
    why              VARCHAR(20)    CHECK (why IN (
                         'ENTRY', 'MOVED_IN', 'SALE_VOID', 'CATEGORY',                       -- TO_CHECK
                         'SOLD', 'REMOVED', 'MOVED_OUT',                                     -- LEFT (SOLD, REMOVED also UNEXPECTED)
                         'OTHER_BRANCH', 'OTHER_CATEGORY', 'UNKNOWN')),                      -- UNEXPECTED
    in_start         BOOLEAN        NOT NULL,          -- in stock when the count started
    moved            BOOLEAN        NOT NULL,          -- arrived or moved during the count
    tag_id           BIGINT,                           -- NULL for a code nobody knows and another branch's piece
    category_name    VARCHAR(100),
    purity_code      VARCHAR(20),
    gross_wt         NUMERIC(12, 3),
    net_wt           NUMERIC(12, 3),
    fine_wt          NUMERIC(12, 3),
    last_movement_id BIGINT,
    scanned_at       TIMESTAMPTZ,                      -- the first scan; NULL: never scanned
    scanned_by       VARCHAR(60),
    typed            BOOLEAN        NOT NULL,          -- scanned, but NO scan of it, by anyone, came from a scanner
    CONSTRAINT ux_stock_count_piece UNIQUE (count_id, code),
    CONSTRAINT ck_stock_count_piece_why CHECK ((why IS NULL) = (outcome IN ('FOUND', 'MISSING'))),
    -- Another branch's piece is only the code that was read (D16), never its weight.
    CONSTRAINT ck_stock_count_piece_details CHECK (CASE WHEN why IN ('OTHER_BRANCH', 'UNKNOWN')
        THEN num_nonnulls(tag_id, category_name, purity_code, gross_wt, net_wt, fine_wt, last_movement_id) = 0
        ELSE num_nulls(tag_id, category_name, purity_code, gross_wt, net_wt, fine_wt) = 0 END),
    CONSTRAINT ck_stock_count_piece_scanned CHECK (
        CASE outcome WHEN 'FOUND' THEN scanned_at IS NOT NULL WHEN 'UNEXPECTED' THEN scanned_at IS NOT NULL
                     WHEN 'MISSING' THEN scanned_at IS NULL WHEN 'TO_CHECK' THEN scanned_at IS NULL ELSE TRUE END)
);

CREATE INDEX idx_stock_count_piece_outcome ON inventory.stock_count_piece (count_id, outcome);

-- 5. Append-only, for every login.
CREATE OR REPLACE FUNCTION inventory.guard_stock_count_rows()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'STOCK_COUNT_APPEND_ONLY' USING ERRCODE = 'CFS08',
        DETAIL = format('%s.%s is append-only: %s is not allowed.', TG_TABLE_SCHEMA, TG_TABLE_NAME, TG_OP);
END;
$$;

-- 6. The start list belongs to the transaction that starts the count, the result to the one that ends it. xmin = the
--    transaction that wrote the count's row (explained in 116). A STATEMENT trigger with a transition table ("all rows this
--    INSERT added", REFERENCING NEW TABLE): one check for 5,000 rows, not 5,000 checks.
CREATE OR REPLACE FUNCTION inventory.stock_count_rows_with_count()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
BEGIN
    IF EXISTS (
        SELECT 1 FROM (SELECT DISTINCT count_id FROM added) a JOIN inventory.stock_count c ON c.id = a.count_id
        WHERE c.xmin::text::bigint <> pg_current_xact_id()::text::bigint % 4294967296
           OR (c.status = 'OPEN') <> (TG_TABLE_NAME = 'stock_count_start')) THEN
        RAISE EXCEPTION 'STOCK_COUNT_ROWS_LATE' USING ERRCODE = 'CFS09',
            DETAIL = format('%s is written only by the transaction that starts or ends its count.', TG_TABLE_NAME);
    END IF;
    RETURN NULL;
END;
$$;

DO $$
DECLARE
    t TEXT;
BEGIN
    FOREACH t IN ARRAY ARRAY['stock_count_start', 'stock_count_scan', 'stock_count_piece'] LOOP
        EXECUTE format('CREATE TRIGGER trg_%1$s_append_only BEFORE UPDATE OR DELETE ON inventory.%1$I
                        FOR EACH ROW EXECUTE FUNCTION inventory.guard_stock_count_rows()', t);
        EXECUTE format('CREATE TRIGGER trg_%1$s_no_truncate BEFORE TRUNCATE ON inventory.%1$I
                        FOR EACH STATEMENT EXECUTE FUNCTION inventory.guard_stock_count_rows()', t);
        IF t <> 'stock_count_scan' THEN
            EXECUTE format('CREATE TRIGGER trg_%1$s_with_count AFTER INSERT ON inventory.%1$I
                            REFERENCING NEW TABLE AS added
                            FOR EACH STATEMENT EXECUTE FUNCTION inventory.stock_count_rows_with_count()', t);
        END IF;
    END LOOP;
END $$;

-- 7. Audit columns and change history of the count itself (the history also refuses TRUNCATE).
CALL core.sync_audit_triggers();
CALL audit.attach_row_history('inventory.stock_count');

-- 8. D17: the default privileges gave the app full DML; take back what these tables never need. AppRoleCheck lists the same.
REVOKE DELETE ON inventory.stock_count FROM caratflow_app;
REVOKE UPDATE, DELETE ON inventory.stock_count_start, inventory.stock_count_scan, inventory.stock_count_piece FROM caratflow_app;

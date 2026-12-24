-- ============================================================================
-- Day close (D21): the shop counts its cash at the end of the day and CaratFlow says whether it is right.
--
--     cash.movement  cash that moves without a bill: opening money (only before the branch's first closing), money added,
--                    taken to the bank, a small expense, taken by the owner, other. A mistake is corrected by an opposite
--                    entry that names the first. Also the money taken out at a closing (closing_id set).
--     cash.count     every count of the notes, with what was expected at that moment (one statement, one snapshot). A
--                    second count is a new row, never instead of the first.
--     cash.closing   the day's closing: which count it closes with, the reason, money taken out, what stays for tomorrow.
--
-- Expected (worked out by the API in ONE INSERT .. SELECT, under the branch lock, from the same sums as the bills list):
--     what the last closing left in the drawer + late cash of that closing + cash on bills - cash given back on voids
--     + other cash in - cash out. Late cash: the last closing's days summed again now, minus what its count stored.
--
-- What the database guarantees here (for every login):
--     1. nothing in the schema is ever updated, deleted or truncated (CFC01);
--     2. a correction is the opposite direction, same kind, amount and branch, of an entry that is not a correction,
--        and an entry is corrected at most once (CFC02);
--     3. BANK and OWNER entries need an active OWNER, ADMIN or MANAGER (CFC03);
--     4. money taken out at a closing is written only by the transaction that writes that closing, and adds up to the
--        closing's taken_out at COMMIT (CFC04);
--     5. OPENING entries only until the branch's first closing (CFC05);
--     6. no count and no closing for a day on or before the branch's last closing; one closing per branch and day (CFC06);
--     7. a closing uses the LATEST count of its day, made after the last closing (CFC07); a difference above the
--        setting cash_difference_limit needs a reason (CFC08).
--
-- Backward compatible (AGENTS.md): a new schema and new tables only. LIMIT (as in 103 / 109 / 116 / 119): the owner login
-- can still DISABLE TRIGGER; caratflow_app can't (D17).
-- ============================================================================

-- 1. The schema and its rights (D17). A new schema gets USAGE and default privileges here; the backup login's global
--    default privileges (117) already cover it. Append-only: UPDATE and DELETE are taken back in step 8.
CREATE SCHEMA cash;
GRANT USAGE ON SCHEMA cash TO caratflow_app;
ALTER DEFAULT PRIVILEGES IN SCHEMA cash GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO caratflow_app;
ALTER DEFAULT PRIVILEGES IN SCHEMA cash GRANT USAGE, SELECT ON SEQUENCES TO caratflow_app;

-- 2. Counts. counted is worked out by the database from the notes, so it can never disagree with them.
CREATE TABLE cash.count (
    id              BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    branch_id       BIGINT         NOT NULL REFERENCES core.branches(id),
    business_day    DATE           NOT NULL,                -- the day being closed (Indian day, from the API)
    count_no        SMALLINT       NOT NULL CHECK (count_no > 0),
    count_key       UUID           NOT NULL UNIQUE,         -- made by the browser: a repeat after a lost answer
    notes_500       INTEGER        NOT NULL CHECK (notes_500 BETWEEN 0 AND 100000),
    notes_200       INTEGER        NOT NULL CHECK (notes_200 BETWEEN 0 AND 100000),
    notes_100       INTEGER        NOT NULL CHECK (notes_100 BETWEEN 0 AND 100000),
    notes_50        INTEGER        NOT NULL CHECK (notes_50  BETWEEN 0 AND 100000),
    notes_20        INTEGER        NOT NULL CHECK (notes_20  BETWEEN 0 AND 100000),
    notes_10        INTEGER        NOT NULL CHECK (notes_10  BETWEEN 0 AND 100000),
    coins           NUMERIC(14, 2) NOT NULL CHECK (coins >= 0),
    counted         NUMERIC(14, 2) GENERATED ALWAYS AS (
                        500 * notes_500 + 200 * notes_200 + 100 * notes_100 + 50 * notes_50 + 20 * notes_20 + 10 * notes_10
                        + coins) STORED,
    -- The snapshot: what the drawer should hold, and its parts. The parts of the range are kept so that the next closing
    -- can find late cash (the same days summed again, minus these).
    prev_closing_id BIGINT,                                 -- the closing this one builds on; NULL: the first
    from_day        DATE           NOT NULL,
    opening         NUMERIC(14, 2) NOT NULL,                -- carried_forward of prev_closing_id (0 for the first)
    late            NUMERIC(14, 2) NOT NULL,                -- cash that moved on prev_closing_id's days after its count
    bills_cash      NUMERIC(14, 2) NOT NULL,                -- cash received on bills of from_day..business_day
    refunds_cash    NUMERIC(14, 2) NOT NULL,                -- cash given back on voids on those days
    other_in        NUMERIC(14, 2) NOT NULL,                -- cash.movement IN on those days (not at a closing)
    other_out       NUMERIC(14, 2) NOT NULL,                -- cash.movement OUT on those days (not at a closing)
    expected        NUMERIC(14, 2) NOT NULL,
    -- How many cash rows the snapshot saw: the API compares them with today's to say "2 bills came after this count",
    -- from the snapshot itself, without comparing two clocks.
    bills_seen      INTEGER        NOT NULL CHECK (bills_seen >= 0),   -- bills of the range with a cash payment
    refunds_seen    INTEGER        NOT NULL CHECK (refunds_seen >= 0), -- cash refunds of the range
    entries_seen    INTEGER        NOT NULL CHECK (entries_seen >= 0), -- cash.movement rows of the range (not at a closing)
    difference      NUMERIC(14, 2) GENERATED ALWAYS AS (
                        500 * notes_500 + 200 * notes_200 + 100 * notes_100 + 50 * notes_50 + 20 * notes_20 + 10 * notes_10
                        + coins - expected) STORED,
    -- UPI, card, bank, cheque: the day's sums (in - given back), and the machine slips typed by the counter.
    card_total      NUMERIC(14, 2) NOT NULL,
    upi_total       NUMERIC(14, 2) NOT NULL,
    bank_total      NUMERIC(14, 2) NOT NULL,
    cheque_total    NUMERIC(14, 2) NOT NULL,
    card_slip       NUMERIC(14, 2) CHECK (card_slip >= 0),
    upi_slip        NUMERIC(14, 2) CHECK (upi_slip >= 0),
    created_at      TIMESTAMPTZ    NOT NULL DEFAULT clock_timestamp(),
    created_by      VARCHAR(60)    NOT NULL REFERENCES core.users(id)
                                   DEFAULT NULLIF(current_setting('app.current_user_id', true), ''),
    CONSTRAINT ck_cash_count_range CHECK (from_day <= business_day),
    CONSTRAINT ck_cash_count_expected CHECK (expected = opening + late + bills_cash - refunds_cash + other_in - other_out),
    CONSTRAINT ux_cash_count_no UNIQUE (branch_id, business_day, count_no)
);

-- 3. Closings. One per branch and day; the parts and the difference are the count's.
CREATE TABLE cash.closing (
    id              BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    branch_id       BIGINT         NOT NULL REFERENCES core.branches(id),
    business_day    DATE           NOT NULL,
    count_id        BIGINT         NOT NULL UNIQUE REFERENCES cash.count(id),
    close_key       UUID           NOT NULL UNIQUE,
    reason          VARCHAR(500),
    taken_out       NUMERIC(14, 2) NOT NULL DEFAULT 0 CHECK (taken_out >= 0),
    carried_forward NUMERIC(14, 2) NOT NULL CHECK (carried_forward >= 0), -- set by the guard: counted - taken_out
    created_at      TIMESTAMPTZ    NOT NULL DEFAULT clock_timestamp(),
    created_by      VARCHAR(60)    NOT NULL REFERENCES core.users(id)
                                   DEFAULT NULLIF(current_setting('app.current_user_id', true), ''),
    CONSTRAINT ux_cash_closing_day UNIQUE (branch_id, business_day)
);

ALTER TABLE cash.count ADD CONSTRAINT fk_cash_count_prev FOREIGN KEY (prev_closing_id) REFERENCES cash.closing(id);

-- 4. Cash in and out without a bill.
CREATE TABLE cash.movement (
    id           BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    branch_id    BIGINT         NOT NULL REFERENCES core.branches(id),
    business_day DATE           NOT NULL,                   -- Indian day, from the API clock (read once)
    direction    VARCHAR(3)     NOT NULL CHECK (direction IN ('IN', 'OUT')),
    kind         VARCHAR(10)    NOT NULL CHECK (kind IN ('OPENING', 'ADDED', 'BANK', 'EXPENSE', 'OWNER', 'OTHER')),
    amount       NUMERIC(14, 2) NOT NULL CHECK (amount > 0),
    note         VARCHAR(200),
    corrects_id  BIGINT         UNIQUE REFERENCES cash.movement(id), -- at most one correction per entry
    closing_id   BIGINT         REFERENCES cash.closing(id),         -- money taken out at that closing
    entry_key    UUID           NOT NULL UNIQUE,
    created_at   TIMESTAMPTZ    NOT NULL DEFAULT clock_timestamp(),
    created_by   VARCHAR(60)    NOT NULL REFERENCES core.users(id)
                                DEFAULT NULLIF(current_setting('app.current_user_id', true), ''),
    -- The kind decides the direction; a correction goes the other way.
    CONSTRAINT ck_cash_movement_direction CHECK (
        corrects_id IS NOT NULL OR kind = 'OTHER'
        OR (kind IN ('OPENING', 'ADDED') AND direction = 'IN')
        OR (kind IN ('BANK', 'EXPENSE', 'OWNER') AND direction = 'OUT')),
    -- Money added, an expense, "other" and every correction say why.
    CONSTRAINT ck_cash_movement_note CHECK (
        (kind NOT IN ('ADDED', 'EXPENSE', 'OTHER') AND corrects_id IS NULL) OR btrim(COALESCE(note, '')) <> ''),
    CONSTRAINT ck_cash_movement_closing CHECK (
        closing_id IS NULL OR (kind IN ('BANK', 'OWNER') AND direction = 'OUT' AND corrects_id IS NULL))
);

CREATE INDEX idx_cash_movement_day ON cash.movement (branch_id, business_day);
CREATE INDEX idx_cash_movement_closing ON cash.movement (closing_id) WHERE closing_id IS NOT NULL;

-- 5. Append-only, for every login.
CREATE OR REPLACE FUNCTION cash.append_only()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'CASH_APPEND_ONLY' USING ERRCODE = 'CFC01',
        DETAIL = format('%s.%s is append-only: %s is not allowed.', TG_TABLE_SCHEMA, TG_TABLE_NAME, TG_OP);
END;
$$;

DO $$
DECLARE
    t TEXT;
BEGIN
    FOREACH t IN ARRAY ARRAY['movement', 'count', 'closing'] LOOP
        EXECUTE format('CREATE TRIGGER trg_%1$s_append_only BEFORE UPDATE OR DELETE ON cash.%1$I
                        FOR EACH ROW EXECUTE FUNCTION cash.append_only()', t);
        EXECUTE format('CREATE TRIGGER trg_%1$s_no_truncate BEFORE TRUNCATE ON cash.%1$I
                        FOR EACH STATEMENT EXECUTE FUNCTION cash.append_only()', t);
    END LOOP;
END $$;

-- 6. An entry: its role, its correction, its closing, the opening rule.
CREATE OR REPLACE FUNCTION cash.guard_movement()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
DECLARE
    v_role TEXT;
    o      cash.movement%ROWTYPE;
    c      RECORD;
BEGIN
    -- Inline, not a helper function: a trigger needs no EXECUTE right, but a function it calls would (D17: the app has none).
    SELECT u.role INTO v_role FROM core.users u WHERE u.id = NEW.created_by AND u.is_active;
    IF v_role IS NULL THEN
        RAISE EXCEPTION 'CASH_ROLE_NOT_ALLOWED' USING ERRCODE = 'CFC03';
    END IF;
    -- Taken to the bank or by the owner: OWNER, ADMIN, MANAGER only (cash.takeOut), also when it is a correction.
    IF NEW.kind IN ('BANK', 'OWNER') AND v_role NOT IN ('OWNER', 'ADMIN', 'MANAGER') THEN
        RAISE EXCEPTION 'CASH_ROLE_NOT_ALLOWED' USING ERRCODE = 'CFC03',
            DETAIL = format('a %s entry needs OWNER, ADMIN or MANAGER, not %s.', NEW.kind, v_role);
    END IF;

    IF NEW.corrects_id IS NOT NULL THEN
        SELECT * INTO o FROM cash.movement WHERE id = NEW.corrects_id;
        IF o.id IS NULL OR o.corrects_id IS NOT NULL OR o.branch_id <> NEW.branch_id OR o.kind <> NEW.kind
           OR o.amount <> NEW.amount OR o.direction = NEW.direction THEN
            RAISE EXCEPTION 'CASH_CORRECTION_INVALID' USING ERRCODE = 'CFC02',
                DETAIL = format('entry %s: a correction is the opposite direction of the same kind and amount, of an entry that is not itself a correction.', NEW.corrects_id);
        END IF;
    ELSIF NEW.kind = 'OPENING'
          AND EXISTS (SELECT 1 FROM cash.closing WHERE branch_id = NEW.branch_id) THEN
        RAISE EXCEPTION 'CASH_OPENING_AFTER_CLOSING' USING ERRCODE = 'CFC05',
            DETAIL = format('branch %s has a closing: the opening money comes from the last count.', NEW.branch_id);
    END IF;

    IF NEW.closing_id IS NOT NULL THEN
        -- xmin = the transaction that wrote the closing (explained in 116): only that one adds its take-outs.
        SELECT cl.branch_id, cl.business_day, cl.xmin::text::bigint AS xmin INTO c FROM cash.closing cl WHERE cl.id = NEW.closing_id;
        IF c.xmin <> pg_current_xact_id()::text::bigint % 4294967296 OR c.branch_id <> NEW.branch_id
           OR c.business_day <> NEW.business_day THEN
            RAISE EXCEPTION 'CASH_CLOSING_ROWS_LATE' USING ERRCODE = 'CFC04',
                DETAIL = format('money taken out at closing %s is written only with that closing.', NEW.closing_id);
        END IF;
    END IF;
    RETURN NEW;
END;
$$;

CREATE TRIGGER trg_movement_guard BEFORE INSERT ON cash.movement
    FOR EACH ROW EXECUTE FUNCTION cash.guard_movement();

-- 7. A count: not for a closed day, and built on the branch's last closing.
CREATE OR REPLACE FUNCTION cash.guard_count()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
DECLARE
    v_last RECORD;
BEGIN
    IF NOT EXISTS (SELECT 1 FROM core.users u WHERE u.id = NEW.created_by AND u.is_active) THEN
        RAISE EXCEPTION 'CASH_ROLE_NOT_ALLOWED' USING ERRCODE = 'CFC03';
    END IF;
    SELECT id, business_day INTO v_last FROM cash.closing WHERE branch_id = NEW.branch_id ORDER BY business_day DESC LIMIT 1;
    IF v_last.id IS NOT NULL AND (NEW.business_day <= v_last.business_day OR NEW.prev_closing_id IS DISTINCT FROM v_last.id
                                  OR NEW.from_day <> v_last.business_day + 1) THEN
        RAISE EXCEPTION 'CASH_DAY_CLOSED' USING ERRCODE = 'CFC06',
            DETAIL = format('branch %s was closed up to %s.', NEW.branch_id, v_last.business_day);
    END IF;
    IF v_last.id IS NULL AND NEW.prev_closing_id IS NOT NULL THEN
        RAISE EXCEPTION 'CASH_DAY_CLOSED' USING ERRCODE = 'CFC06';
    END IF;
    RETURN NEW;
END;
$$;

CREATE TRIGGER trg_count_guard BEFORE INSERT ON cash.count
    FOR EACH ROW EXECUTE FUNCTION cash.guard_count();

-- 8. A closing: the latest count of its day, still built on the last closing; a reason above the limit; carried forward.
CREATE OR REPLACE FUNCTION cash.guard_closing()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
DECLARE
    k       cash.count%ROWTYPE;
    v_last  BIGINT;
    v_limit NUMERIC;
BEGIN
    IF NOT EXISTS (SELECT 1 FROM core.users u WHERE u.id = NEW.created_by AND u.is_active) THEN
        RAISE EXCEPTION 'CASH_ROLE_NOT_ALLOWED' USING ERRCODE = 'CFC03';
    END IF;
    SELECT * INTO k FROM cash.count WHERE id = NEW.count_id;
    SELECT id INTO v_last FROM cash.closing WHERE branch_id = NEW.branch_id ORDER BY business_day DESC LIMIT 1;
    IF k.branch_id <> NEW.branch_id OR k.business_day <> NEW.business_day
       OR k.prev_closing_id IS DISTINCT FROM v_last
       OR EXISTS (SELECT 1 FROM cash.count n WHERE n.branch_id = k.branch_id AND n.business_day = k.business_day
                                               AND n.count_no > k.count_no) THEN
        RAISE EXCEPTION 'CASH_COUNT_NOT_LATEST' USING ERRCODE = 'CFC07',
            DETAIL = format('count %s is not the latest count of %s after the last closing.', NEW.count_id, NEW.business_day);
    END IF;

    -- A missing or broken setting counts as 0: every difference then needs a reason (failing closed).
    BEGIN
        SELECT (value #>> '{}')::numeric INTO v_limit FROM core.system_settings WHERE key = 'cash_difference_limit';
    EXCEPTION WHEN others THEN
        v_limit := 0;
    END;
    IF abs(k.difference) > GREATEST(COALESCE(v_limit, 0), 0) AND btrim(COALESCE(NEW.reason, '')) = '' THEN
        RAISE EXCEPTION 'CASH_REASON_REQUIRED' USING ERRCODE = 'CFC08',
            DETAIL = format('difference %s is above the limit %s.', k.difference, COALESCE(v_limit, 0));
    END IF;

    NEW.carried_forward := k.counted - NEW.taken_out;
    NEW.created_at := clock_timestamp();
    RETURN NEW;
END;
$$;

CREATE TRIGGER trg_closing_guard BEFORE INSERT ON cash.closing
    FOR EACH ROW EXECUTE FUNCTION cash.guard_closing();

-- At COMMIT: the take-out rows add up to taken_out (they are written after the closing row, which they reference).
CREATE OR REPLACE FUNCTION cash.check_closing()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
DECLARE
    v_out NUMERIC;
BEGIN
    SELECT COALESCE(sum(amount), 0) INTO v_out FROM cash.movement WHERE closing_id = NEW.id;
    IF v_out <> NEW.taken_out THEN
        RAISE EXCEPTION 'CASH_CLOSING_ROWS_LATE' USING ERRCODE = 'CFC04',
            DETAIL = format('closing %s: taken out %s, entries %s.', NEW.id, NEW.taken_out, v_out);
    END IF;
    RETURN NULL;
END;
$$;

CREATE CONSTRAINT TRIGGER trg_closing_check AFTER INSERT ON cash.closing
    DEFERRABLE INITIALLY DEFERRED
    FOR EACH ROW EXECUTE FUNCTION cash.check_closing();

-- 9. D17: an append-only schema. AppRoleCheck lists the same rights, so a missing REVOKE stops the API at startup.
--    No EXECUTE for PUBLIC on the new trigger functions (the default privileges of 111 already say so; written out here).
REVOKE UPDATE, DELETE ON cash.movement, cash.count, cash.closing FROM caratflow_app;
REVOKE EXECUTE ON ALL ROUTINES IN SCHEMA cash FROM PUBLIC;

-- 10. Change history (D15). The rows never change, so they are their own history; attached anyway, so the owner sees them
--     in the same report as everything else (as the bill refunds, 116).
CALL audit.attach_row_history('cash.movement');
CALL audit.attach_row_history('cash.count');
CALL audit.attach_row_history('cash.closing');

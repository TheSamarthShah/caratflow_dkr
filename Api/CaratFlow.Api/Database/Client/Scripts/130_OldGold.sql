-- ============================================================================
-- The old gold book (D22), step 1: every piece of old gold a posted bill took becomes a packet, and a second person weighs it
-- without seeing what the cashier typed.
--
-- Why 130 and not the reserved 122: scripts run in number order. A new shop would run 122 before 123 to 129, an existing one
-- after them: one script, two different databases.
--
--     oldgold.lot        one packet: its bill line copied, who took it, and where it is now (place).
--     oldgold.lot_check  one weighing, or "not found". What was typed, and the difference to the bill.
--     oldgold.lot_note   the reason for a difference, given after it was shown. At most one per weighing.
--     oldgold.lot_move   every change of place: from, to, who, when.
--
--         COUNTER --weighed--> SAFE --bill voided--> RETURNED
--            |  \--bill voided--> RETURNED
--            \--not found--> MISSING --found and weighed--> SAFE        (a manager can also find a packet gone from the safe)
--
-- WHO WRITES WHAT. caratflow_app may only read lots and moves, and add weighings and notes. Packets and moves are written by
-- the trigger functions below, which are SECURITY DEFINER: they run with the rights of the function's owner, not of the login
-- that caused them (as audit.record_row_change, 109). So no bug in the API, and nobody with its login, can invent a packet,
-- change one or move one. search_path is pinned, as always for SECURITY DEFINER, so nobody can shadow a table they use.
--
-- What the database guarantees (class 'CF', mapped by PostgresErrorMap):
--     CFG01 OLD_GOLD_APPEND_ONLY   409  UPDATE, DELETE or TRUNCATE (only a lot's place moves, and only from in here)
--     CFG02 OLD_GOLD_ROLE          403  a weighing or note by a role that may not
--     CFG03 OLD_GOLD_OWN_PACKET    403  one's own packet, unless one is the OWNER (marked same_person)
--     CFG04 OLD_GOLD_RETURNED      409  a packet that went back to the customer
--     CFG05 OLD_GOLD_VOID_MISSING  409  a void of a bill whose packet is missing: there is nothing to give back
--     CFG06 OLD_GOLD_VOID_SAFE     403  a void by a cashier of a bill whose packet is in the safe
--     CFG07 OLD_GOLD_IN_SAFE       409  a cashier weighing a packet that is in the safe already: somebody was first
--
-- LOCKS. Posting and voiding hold the bill's row and then its lots by id; a weighing holds one lot and no bill. So nobody can
-- wait for somebody who waits for them.
--
-- Backward compatible (AGENTS.md): new tables only. The previous API version posts and voids as before and the packets still
-- appear, because the triggers sit on sales.invoice. LIMIT (as in 103 / 109): the owner login can DISABLE TRIGGER.
-- ============================================================================

-- 1. The schema and its rights (D17).
CREATE SCHEMA oldgold;
GRANT USAGE ON SCHEMA oldgold TO caratflow_app;
ALTER DEFAULT PRIVILEGES IN SCHEMA oldgold GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO caratflow_app;
ALTER DEFAULT PRIVILEGES IN SCHEMA oldgold GRANT USAGE, SELECT ON SEQUENCES TO caratflow_app;

-- 2. Packets. The figures are copies of the bill's line, which never changes once posted (D6).
CREATE TABLE oldgold.lot (
    id                  BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    branch_id           BIGINT         NOT NULL REFERENCES core.branches(id),
    invoice_id          BIGINT         NOT NULL REFERENCES sales.invoice(id),
    invoice_old_gold_id BIGINT         NOT NULL UNIQUE REFERENCES sales.invoice_old_gold(id),
    lot_no              VARCHAR(30)    NOT NULL UNIQUE,   -- invoice number and line: MAIN/2627/000123-1
    taken_on            DATE           NOT NULL,          -- the bill's day
    taken_at            TIMESTAMPTZ    NOT NULL,
    taken_by            VARCHAR(60)    REFERENCES core.users(id), -- NULL only if the bill itself doesn't know
    description         VARCHAR(200)   NOT NULL,
    metal_type          VARCHAR(20)    NOT NULL,
    gross_wt            NUMERIC(12, 3) NOT NULL,
    less_wt             NUMERIC(12, 3) NOT NULL,
    net_wt              NUMERIC(12, 3) NOT NULL,
    touch_percent       NUMERIC(6, 3)  NOT NULL,
    fine_wt             NUMERIC(12, 3) NOT NULL,
    rate_per_gram       NUMERIC(12, 4) NOT NULL,          -- per gram of fine metal, as on the bill
    amount              NUMERIC(14, 2) NOT NULL,
    place               VARCHAR(10)    NOT NULL DEFAULT 'COUNTER' CHECK (place IN ('COUNTER', 'SAFE', 'MISSING', 'RETURNED'))
);
CREATE INDEX idx_lot_invoice ON oldgold.lot (invoice_id);
CREATE INDEX idx_lot_branch_day ON oldgold.lot (branch_id, taken_on);
-- The only packets the counter, the day close and the summary look for: a handful, however old the shop is.
CREATE INDEX idx_lot_open ON oldgold.lot (branch_id, taken_on) WHERE place IN ('COUNTER', 'MISSING');

-- 3. Weighings.
CREATE TABLE oldgold.lot_check (
    id              BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    lot_id          BIGINT         NOT NULL REFERENCES oldgold.lot(id),
    check_no        SMALLINT       NOT NULL,              -- set by the guard
    check_key       UUID           NOT NULL UNIQUE,       -- made by the browser: a repeat after a lost answer
    business_day    DATE           NOT NULL,              -- the Indian day, from the API's clock
    found           BOOLEAN        NOT NULL,
    gross_wt        NUMERIC(12, 3) CHECK (gross_wt > 0),
    less_wt         NUMERIC(12, 3) CHECK (less_wt >= 0),
    net_wt          NUMERIC(12, 3) GENERATED ALWAYS AS (gross_wt - less_wt) STORED CHECK (net_wt > 0),
    touch_percent   NUMERIC(6, 3)  CHECK (touch_percent > 0 AND touch_percent <= 100),
    -- Set by the guard. Differences: weighed minus bill, so below 0 the shop paid for more than it got.
    fine_wt         NUMERIC(12, 3),
    gross_diff_wt   NUMERIC(12, 3) NOT NULL,
    fine_diff_wt    NUMERIC(12, 3) NOT NULL,
    diff_amount     NUMERIC(14, 2) NOT NULL,              -- at the bill's own rate
    limit_amount    NUMERIC(14, 2) NOT NULL,              -- the shop's limit at that moment
    needs_reason    BOOLEAN        NOT NULL,
    same_person     BOOLEAN        NOT NULL,              -- the owner weighed what the owner took
    checked_at      TIMESTAMPTZ    NOT NULL,
    checked_by      VARCHAR(60)    NOT NULL REFERENCES core.users(id),
    CONSTRAINT ux_lot_check_no UNIQUE (lot_id, check_no),
    CONSTRAINT ck_lot_check_found CHECK (
        (found AND gross_wt IS NOT NULL AND less_wt IS NOT NULL AND touch_percent IS NOT NULL)
        OR (NOT found AND gross_wt IS NULL AND less_wt IS NULL AND touch_percent IS NULL))
);
CREATE INDEX idx_lot_check_day ON oldgold.lot_check (business_day);

CREATE TABLE oldgold.lot_note (
    check_id  BIGINT       PRIMARY KEY REFERENCES oldgold.lot_check(id),
    note      VARCHAR(500) NOT NULL CHECK (btrim(note) <> ''),
    noted_at  TIMESTAMPTZ  NOT NULL,
    noted_by  VARCHAR(60)  NOT NULL REFERENCES core.users(id)
);

-- 4. Moves.
CREATE TABLE oldgold.lot_move (
    id         BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    lot_id     BIGINT      NOT NULL REFERENCES oldgold.lot(id),
    from_place VARCHAR(10),                               -- NULL: taken in
    to_place   VARCHAR(10) NOT NULL,
    check_id   BIGINT      REFERENCES oldgold.lot_check(id), -- the weighing that moved it; NULL: the bill did
    moved_at   TIMESTAMPTZ NOT NULL,
    moved_by   VARCHAR(60) REFERENCES core.users(id)
);
CREATE INDEX idx_lot_move_lot ON oldgold.lot_move (lot_id, id);

-- 5. Append-only, for every login. A lot's place alone may change (the app login has no UPDATE at all, see step 11).
CREATE FUNCTION oldgold.append_only()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
BEGIN
    IF TG_TABLE_NAME = 'lot' AND TG_OP = 'UPDATE' AND (to_jsonb(OLD) - 'place') = (to_jsonb(NEW) - 'place') THEN
        RETURN NEW;
    END IF;
    RAISE EXCEPTION 'OLD_GOLD_APPEND_ONLY' USING ERRCODE = 'CFG01',
        DETAIL = format('%s.%s is append-only: %s is not allowed.', TG_TABLE_SCHEMA, TG_TABLE_NAME, TG_OP);
END;
$$;

DO $$
DECLARE
    t TEXT;
BEGIN
    FOREACH t IN ARRAY ARRAY['lot', 'lot_check', 'lot_note', 'lot_move'] LOOP
        EXECUTE format('CREATE TRIGGER trg_%1$s_append_only BEFORE UPDATE OR DELETE ON oldgold.%1$I
                        FOR EACH ROW EXECUTE FUNCTION oldgold.append_only()', t);
        EXECUTE format('CREATE TRIGGER trg_%1$s_no_truncate BEFORE TRUNCATE ON oldgold.%1$I
                        FOR EACH STATEMENT EXECUTE FUNCTION oldgold.append_only()', t);
    END LOOP;
END $$;

-- 6. A bill is posted: its packets. DEFERRED = run at COMMIT, when the bill's old gold is certainly written, whichever order
--    the API writes in. The bill and its packets are one transaction: both or neither.
CREATE FUNCTION oldgold.take_in()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
BEGIN
    WITH new_lot AS (
        INSERT INTO oldgold.lot (branch_id, invoice_id, invoice_old_gold_id, lot_no, taken_on, taken_at, taken_by, description,
                                 metal_type, gross_wt, less_wt, net_wt, touch_percent, fine_wt, rate_per_gram, amount)
        SELECT i.branch_id, i.id, o.id, i.invoice_no || '-' || o.line_no, i.invoice_date, COALESCE(i.posted_at, i.updated_at),
               COALESCE(i.posted_by, i.updated_by, i.created_by), o.description,
               o.metal_type, o.gross_wt, o.less_wt, o.net_wt, o.touch_percent, o.fine_wt, o.rate_per_gram, o.amount
        FROM sales.invoice i JOIN sales.invoice_old_gold o ON o.invoice_id = i.id
        WHERE i.id = NEW.id AND i.status = 'POSTED'
        ON CONFLICT (invoice_old_gold_id) DO NOTHING
        RETURNING id, taken_at, taken_by)
    INSERT INTO oldgold.lot_move (lot_id, from_place, to_place, moved_at, moved_by)
    SELECT id, NULL, 'COUNTER', taken_at, taken_by FROM new_lot;
    RETURN NULL;
END;
$$;

CREATE CONSTRAINT TRIGGER trg_invoice_old_gold_in
    AFTER INSERT OR UPDATE OF status ON sales.invoice
    DEFERRABLE INITIALLY DEFERRED
    FOR EACH ROW WHEN (NEW.status = 'POSTED')
    EXECUTE FUNCTION oldgold.take_in();

-- 7. A bill is voided: its packets go back to the customer, if they are there. At once, not at COMMIT: a refusal comes before
--    anything else is written.
CREATE FUNCTION oldgold.give_back()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
DECLARE
    v_user VARCHAR(60) := NULLIF(current_setting('app.current_user_id', true), '');
    v_role TEXT;
    l      oldgold.lot%ROWTYPE;
BEGIN
    SELECT u.role INTO v_role FROM core.users u WHERE u.id = v_user;
    FOR l IN SELECT * FROM oldgold.lot WHERE invoice_id = NEW.id ORDER BY id FOR UPDATE LOOP
        IF l.place = 'MISSING' THEN
            RAISE EXCEPTION 'OLD_GOLD_VOID_MISSING' USING ERRCODE = 'CFG05', DETAIL = format('packet %s is missing.', l.lot_no);
        END IF;
        IF l.place = 'SAFE' AND COALESCE(v_role, '') NOT IN ('OWNER', 'ADMIN', 'MANAGER') THEN
            RAISE EXCEPTION 'OLD_GOLD_VOID_SAFE' USING ERRCODE = 'CFG06', DETAIL = format('packet %s is in the safe.', l.lot_no);
        END IF;
        IF l.place <> 'RETURNED' THEN
            UPDATE oldgold.lot SET place = 'RETURNED' WHERE id = l.id;
            INSERT INTO oldgold.lot_move (lot_id, from_place, to_place, moved_at, moved_by)
            VALUES (l.id, l.place, 'RETURNED', clock_timestamp(), v_user);
        END IF;
    END LOOP;
    RETURN NULL;
END;
$$;

CREATE TRIGGER trg_invoice_old_gold_back AFTER UPDATE OF status ON sales.invoice
    FOR EACH ROW WHEN (OLD.status = 'POSTED' AND NEW.status = 'VOID')
    EXECUTE FUNCTION oldgold.give_back();

-- 8. A weighing. Everything but the typed figures, the key and the day is worked out here, from the packet, under its lock.
CREATE FUNCTION oldgold.guard_check()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
DECLARE
    v_role TEXT;
    l      oldgold.lot%ROWTYPE;
BEGIN
    NEW.checked_by := NULLIF(current_setting('app.current_user_id', true), '');
    SELECT u.role INTO v_role FROM core.users u WHERE u.id = NEW.checked_by AND u.is_active;
    IF v_role IS NULL OR v_role NOT IN ('OWNER', 'ADMIN', 'MANAGER', 'CASHIER') THEN
        RAISE EXCEPTION 'OLD_GOLD_ROLE' USING ERRCODE = 'CFG02', DETAIL = 'weighing of a packet.';
    END IF;

    -- Two people at one packet, or a void at the same moment: the second waits here and then sees what the first did.
    SELECT * INTO l FROM oldgold.lot WHERE id = NEW.lot_id FOR UPDATE;
    IF l.id IS NULL THEN RETURN NEW; END IF; -- the foreign key refuses it
    IF l.place = 'RETURNED' THEN
        RAISE EXCEPTION 'OLD_GOLD_RETURNED' USING ERRCODE = 'CFG04', DETAIL = format('packet %s went back to the customer.', l.lot_no);
    END IF;
    NEW.same_person := COALESCE(l.taken_by = NEW.checked_by, FALSE);
    IF NEW.same_person AND v_role <> 'OWNER' THEN
        RAISE EXCEPTION 'OLD_GOLD_OWN_PACKET' USING ERRCODE = 'CFG03', DETAIL = format('packet %s was taken by the same user.', l.lot_no);
    END IF;
    IF l.place = 'SAFE' AND v_role = 'CASHIER' THEN
        RAISE EXCEPTION 'OLD_GOLD_IN_SAFE' USING ERRCODE = 'CFG07', DETAIL = format('packet %s is already in the safe.', l.lot_no);
    END IF;

    SELECT COALESCE(max(c.check_no), 0) + 1 INTO NEW.check_no FROM oldgold.lot_check c WHERE c.lot_id = l.id;
    NEW.checked_at := clock_timestamp();
    -- A generated column (net_wt) is not worked out yet in a BEFORE trigger, so the subtraction is written out.
    IF NEW.found THEN
        NEW.fine_wt       := round((NEW.gross_wt - NEW.less_wt) * NEW.touch_percent / 100, 3);
        NEW.gross_diff_wt := NEW.gross_wt - l.gross_wt;
        NEW.fine_diff_wt  := NEW.fine_wt - l.fine_wt;
        NEW.diff_amount   := round(NEW.fine_wt * l.rate_per_gram, 2) - l.amount;
    ELSE
        NEW.fine_wt       := NULL;
        NEW.gross_diff_wt := -l.gross_wt;
        NEW.fine_diff_wt  := -l.fine_wt;
        NEW.diff_amount   := -l.amount;
    END IF;
    -- A missing or broken setting counts as 0: every difference then needs a reason (as in 120).
    BEGIN
        SELECT (s.value #>> '{}')::numeric INTO NEW.limit_amount FROM core.system_settings s WHERE s.key = 'old_gold_difference_limit';
    EXCEPTION WHEN others THEN
        NEW.limit_amount := 0;
    END;
    NEW.limit_amount := GREATEST(COALESCE(NEW.limit_amount, 0), 0);
    NEW.needs_reason := NOT NEW.found OR abs(NEW.diff_amount) > NEW.limit_amount;
    RETURN NEW;
END;
$$;

CREATE TRIGGER trg_lot_check_guard BEFORE INSERT ON oldgold.lot_check
    FOR EACH ROW EXECUTE FUNCTION oldgold.guard_check();

-- After the row is stored (the move names it): the packet is where the weighing says. The lot is still locked.
CREATE FUNCTION oldgold.move_by_check()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
DECLARE
    v_from VARCHAR(10);
    v_to   VARCHAR(10) := CASE WHEN NEW.found THEN 'SAFE' ELSE 'MISSING' END;
BEGIN
    SELECT place INTO v_from FROM oldgold.lot WHERE id = NEW.lot_id;
    IF v_from <> v_to THEN
        UPDATE oldgold.lot SET place = v_to WHERE id = NEW.lot_id;
        INSERT INTO oldgold.lot_move (lot_id, from_place, to_place, check_id, moved_at, moved_by)
        VALUES (NEW.lot_id, v_from, v_to, NEW.id, NEW.checked_at, NEW.checked_by);
    END IF;
    RETURN NULL;
END;
$$;

CREATE TRIGGER trg_lot_check_move AFTER INSERT ON oldgold.lot_check
    FOR EACH ROW EXECUTE FUNCTION oldgold.move_by_check();

-- 9. The reason: by the one who weighed, or by OWNER, ADMIN, MANAGER.
CREATE FUNCTION oldgold.guard_note()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
BEGIN
    NEW.noted_by := NULLIF(current_setting('app.current_user_id', true), '');
    NEW.noted_at := clock_timestamp();
    IF NOT EXISTS (
        SELECT 1 FROM core.users u JOIN oldgold.lot_check c ON c.id = NEW.check_id
        WHERE u.id = NEW.noted_by AND u.is_active
          AND (u.role IN ('OWNER', 'ADMIN', 'MANAGER') OR (u.role = 'CASHIER' AND c.checked_by = u.id))) THEN
        RAISE EXCEPTION 'OLD_GOLD_ROLE' USING ERRCODE = 'CFG02', DETAIL = 'reason for a difference.';
    END IF;
    RETURN NEW;
END;
$$;

CREATE TRIGGER trg_lot_note_guard BEFORE INSERT ON oldgold.lot_note
    FOR EACH ROW EXECUTE FUNCTION oldgold.guard_note();

-- 10. Bills already posted: their packets wait to be weighed like new ones. Voided ones gave their gold back and stay out.
WITH new_lot AS (
    INSERT INTO oldgold.lot (branch_id, invoice_id, invoice_old_gold_id, lot_no, taken_on, taken_at, taken_by, description,
                             metal_type, gross_wt, less_wt, net_wt, touch_percent, fine_wt, rate_per_gram, amount)
    SELECT i.branch_id, i.id, o.id, i.invoice_no || '-' || o.line_no, i.invoice_date, COALESCE(i.posted_at, i.updated_at),
           COALESCE(i.posted_by, i.updated_by, i.created_by), o.description,
           o.metal_type, o.gross_wt, o.less_wt, o.net_wt, o.touch_percent, o.fine_wt, o.rate_per_gram, o.amount
    FROM sales.invoice i JOIN sales.invoice_old_gold o ON o.invoice_id = i.id
    WHERE i.status = 'POSTED'
    ORDER BY i.id, o.line_no
    RETURNING id, taken_at, taken_by)
INSERT INTO oldgold.lot_move (lot_id, from_place, to_place, moved_at, moved_by)
SELECT id, NULL, 'COUNTER', taken_at, taken_by FROM new_lot;

-- 11. D17. AppRoleCheck lists the same rights, so a missing REVOKE stops the API at startup.
REVOKE INSERT, UPDATE, DELETE ON oldgold.lot, oldgold.lot_move FROM caratflow_app;
REVOKE UPDATE, DELETE ON oldgold.lot_check, oldgold.lot_note FROM caratflow_app;
REVOKE EXECUTE ON ALL ROUTINES IN SCHEMA oldgold FROM PUBLIC;

-- 12. The evening summary (D23) tells of every weighing once.
ALTER TABLE summary.day_item DROP CONSTRAINT ck_day_item_kind;
ALTER TABLE summary.day_item ADD CONSTRAINT ck_day_item_kind
    CHECK (kind IN ('BILL', 'VOID', 'CLOSING', 'COUNT', 'ESTIMATE', 'RECEIPT', 'OPENING', 'WEIGHING'));

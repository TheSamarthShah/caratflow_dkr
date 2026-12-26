-- ============================================================================
-- The old gold book (D22), step 2: packets leave the safe, and what became of them.
--
--     oldgold.batch         packets sent out together: to whom, when, by whom. One metal per batch.
--     oldgold.batch_lot     the packets of a batch, with the weights of their LAST weighing in the shop: what must come back.
--     oldgold.batch_result  what became of a batch, once: MELTED (a bar came back), SOLD, or BACK (it came back as it was).
--     oldgold.lot_use       a packet or bar taken out of the safe for something else (new jewellery, sold over the counter),
--                           with a reason. Until CaratFlow has a bullion stock, this is where a bar ends.
--
--         SAFE --sent--> SENT --melted--> MELTED, and its bar is a NEW packet at the COUNTER
--           |              |--sold----> SOLD
--           |              \--back----> COUNTER
--           \--used--> USED
--
-- A bar, and packets that come back, start at the COUNTER on purpose: a second person must weigh them blind (130) before they
-- are in the safe again. The one who records a bar can't also be the only one who has seen it.
--
-- WHO WRITES WHAT, as in 130: caratflow_app adds batches, their packets, results and uses. The numbers, weights, losses, names and
-- times in them, the packets' places and the bar are written by the SECURITY DEFINER triggers here.
--
-- Errors (class 'CF', mapped by PostgresErrorMap), beside CFG01 to CFG07 of 130:
--     CFG08 OLD_GOLD_GONE            409  a weighing of a packet that was sent out, melted, sold or used
--     CFG09 OLD_GOLD_VOID_GONE       409  a void of a bill whose packet is no longer in the shop
--     CFG10 OLD_GOLD_NOT_IN_SAFE     409  sending or using a packet that is not in the safe
--     CFG11 OLD_GOLD_BATCH_INVALID   409  a batch without packets, with two metals, another branch's packet, or a packet added later
--     CFG12 OLD_GOLD_BATCH_DONE      409  a second result for one batch
--
-- LOCKS. Sending: the branch's batch counter, then packets by id. A result: the batch, then its packets by id. A void: the bill,
-- then its packets by id. A weighing or a use: one packet. Packets are always last and in id order, so nobody waits in a circle.
--
-- Backward compatible (AGENTS.md): new tables, nullable columns, a wider CHECK, and two functions of 130 that refuse more only for
-- places that the previous API version never makes.
-- ============================================================================

-- 1. Batches.
CREATE TABLE oldgold.batch (
    id            BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    branch_id     BIGINT        NOT NULL REFERENCES core.branches(id),
    seq_no        INTEGER       NOT NULL,             -- 1, 2, 3 per branch: set by the guard
    batch_no      VARCHAR(20)   NOT NULL UNIQUE,      -- MAIN/OG/0001: set by the guard
    batch_key     UUID          NOT NULL UNIQUE,      -- made by the browser: a repeat after a lost answer
    party_id      BIGINT        NOT NULL REFERENCES core.parties(id),
    metal_type    VARCHAR(20)   NOT NULL,
    paper_no      VARCHAR(60),                        -- the delivery challan or other paper that went along
    note          VARCHAR(200),
    business_day  DATE          NOT NULL,             -- the Indian day, from the API's clock
    sent_at       TIMESTAMPTZ   NOT NULL,
    sent_by       VARCHAR(60)   NOT NULL REFERENCES core.users(id),
    CONSTRAINT ux_batch_seq UNIQUE (branch_id, seq_no)
);
CREATE INDEX idx_batch_day ON oldgold.batch (branch_id, business_day);

CREATE TABLE oldgold.batch_lot (
    batch_id  BIGINT         NOT NULL REFERENCES oldgold.batch(id),
    lot_id    BIGINT         NOT NULL REFERENCES oldgold.lot(id),
    -- Set by the guard, from the packet's last weighing, not from the bill.
    gross_wt  NUMERIC(12, 3) NOT NULL,
    fine_wt   NUMERIC(12, 3) NOT NULL,
    amount    NUMERIC(14, 2) NOT NULL,                -- what the shop gave for it
    PRIMARY KEY (batch_id, lot_id)
);
CREATE INDEX idx_batch_lot_lot ON oldgold.batch_lot (lot_id);

CREATE TABLE oldgold.batch_result (
    batch_id         BIGINT         PRIMARY KEY REFERENCES oldgold.batch(id),
    result_key       UUID           NOT NULL UNIQUE,
    business_day     DATE           NOT NULL,
    outcome          VARCHAR(10)    NOT NULL CHECK (outcome IN ('MELTED', 'SOLD', 'BACK')),
    bar_wt           NUMERIC(12, 3) CHECK (bar_wt > 0),
    touch_percent    NUMERIC(6, 3)  CHECK (touch_percent > 0 AND touch_percent <= 100),
    charges          NUMERIC(14, 2) NOT NULL DEFAULT 0 CHECK (charges >= 0),  -- what the refiner asked; no money is moved here
    sale_amount      NUMERIC(14, 2) CHECK (sale_amount > 0),                  -- before tax; the sale's own invoice is made elsewhere
    paper_no         VARCHAR(60),
    note             VARCHAR(500),
    -- Set by the guard. loss_wt: fine gold expected minus fine gold in the bar; below 0 more came back than expected.
    expected_fine_wt NUMERIC(12, 3) NOT NULL,
    fine_wt          NUMERIC(12, 3),
    loss_wt          NUMERIC(12, 3),
    done_at          TIMESTAMPTZ    NOT NULL,
    done_by          VARCHAR(60)    NOT NULL REFERENCES core.users(id),
    CONSTRAINT ck_batch_result_melted CHECK ((outcome = 'MELTED') = (bar_wt IS NOT NULL) AND (outcome = 'MELTED') = (touch_percent IS NOT NULL)),
    CONSTRAINT ck_batch_result_sold CHECK ((outcome = 'SOLD') = (sale_amount IS NOT NULL))
);
CREATE INDEX idx_batch_result_day ON oldgold.batch_result (business_day);

CREATE TABLE oldgold.lot_use (
    lot_id       BIGINT       PRIMARY KEY REFERENCES oldgold.lot(id),
    business_day DATE         NOT NULL,
    reason       VARCHAR(500) NOT NULL CHECK (btrim(reason) <> ''),
    used_at      TIMESTAMPTZ  NOT NULL,
    used_by      VARCHAR(60)  NOT NULL REFERENCES core.users(id)
);
CREATE INDEX idx_lot_use_day ON oldgold.lot_use (business_day);

-- 2. Packets can now come from a batch (a bar) instead of a bill, and be in more places.
ALTER TABLE oldgold.lot
    ALTER COLUMN invoice_id DROP NOT NULL,
    ALTER COLUMN invoice_old_gold_id DROP NOT NULL,
    ADD COLUMN batch_id BIGINT UNIQUE REFERENCES oldgold.batch(id);   -- the batch this bar was melted from
ALTER TABLE oldgold.lot ADD CONSTRAINT ck_lot_origin CHECK (
    (invoice_id IS NULL) = (invoice_old_gold_id IS NULL) AND (invoice_id IS NULL) = (batch_id IS NOT NULL));
ALTER TABLE oldgold.lot DROP CONSTRAINT lot_place_check;
ALTER TABLE oldgold.lot ADD CONSTRAINT ck_lot_place
    CHECK (place IN ('COUNTER', 'SAFE', 'MISSING', 'RETURNED', 'SENT', 'MELTED', 'SOLD', 'USED'));
CREATE INDEX idx_lot_safe ON oldgold.lot (branch_id, taken_on) WHERE place = 'SAFE';
ALTER TABLE oldgold.lot_move ADD COLUMN batch_id BIGINT REFERENCES oldgold.batch(id);

-- 3. Append-only, for every login (the function of 130).
DO $$
DECLARE
    t TEXT;
BEGIN
    FOREACH t IN ARRAY ARRAY['batch', 'batch_lot', 'batch_result', 'lot_use'] LOOP
        EXECUTE format('CREATE TRIGGER trg_%1$s_append_only BEFORE UPDATE OR DELETE ON oldgold.%1$I
                        FOR EACH ROW EXECUTE FUNCTION oldgold.append_only()', t);
        EXECUTE format('CREATE TRIGGER trg_%1$s_no_truncate BEFORE TRUNCATE ON oldgold.%1$I
                        FOR EACH STATEMENT EXECUTE FUNCTION oldgold.append_only()', t);
    END LOOP;
END $$;

-- 4. The acting user, if they may send, record results and take packets out: OWNER, ADMIN, MANAGER.
CREATE FUNCTION oldgold.sender()
RETURNS VARCHAR LANGUAGE plpgsql STABLE SET search_path = pg_catalog, pg_temp AS $$
DECLARE
    v_user VARCHAR(60) := NULLIF(current_setting('app.current_user_id', true), '');
BEGIN
    IF NOT EXISTS (SELECT 1 FROM core.users u WHERE u.id = v_user AND u.is_active AND u.role IN ('OWNER', 'ADMIN', 'MANAGER')) THEN
        RAISE EXCEPTION 'OLD_GOLD_ROLE' USING ERRCODE = 'CFG02', DETAIL = 'taking old gold out of the safe.';
    END IF;
    RETURN v_user;
END;
$$;

-- 5. A new batch: its number, its sender.
CREATE FUNCTION oldgold.guard_batch()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
BEGIN
    NEW.sent_by := oldgold.sender();
    -- An advisory lock is a lock on a number we choose, not on a row: two batches of one branch queue here for the next number,
    -- and nobody else (billing locks the branch's row) has to wait. It ends with the transaction.
    PERFORM pg_advisory_xact_lock(hashtext('oldgold.batch'), NEW.branch_id::int);
    SELECT COALESCE(max(b.seq_no), 0) + 1 INTO NEW.seq_no FROM oldgold.batch b WHERE b.branch_id = NEW.branch_id;
    SELECT COALESCE(r.invoice_prefix, r.id::text) || '/OG/' || lpad(NEW.seq_no::text, GREATEST(4, length(NEW.seq_no::text)), '0')
    INTO NEW.batch_no FROM core.branches r WHERE r.id = NEW.branch_id;
    NEW.sent_at := clock_timestamp();
    RETURN NEW;
END;
$$;
CREATE TRIGGER trg_batch_guard BEFORE INSERT ON oldgold.batch
    FOR EACH ROW EXECUTE FUNCTION oldgold.guard_batch();

-- 6. A packet goes with it: only in the batch's own transaction, only from this branch's safe, only of its metal.
CREATE FUNCTION oldgold.guard_batch_lot()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
DECLARE
    b RECORD;
    l oldgold.lot%ROWTYPE;
BEGIN
    SELECT x.*, x.xmin::text::bigint AS written_by INTO b FROM oldgold.batch x WHERE x.id = NEW.batch_id;
    SELECT * INTO l FROM oldgold.lot WHERE id = NEW.lot_id FOR UPDATE;
    -- xmin = the transaction that wrote the batch (explained in 116).
    IF b.id IS NULL OR l.id IS NULL OR b.written_by <> pg_current_xact_id()::text::bigint % 4294967296
       OR l.branch_id <> b.branch_id OR l.metal_type <> b.metal_type THEN
        RAISE EXCEPTION 'OLD_GOLD_BATCH_INVALID' USING ERRCODE = 'CFG11', DETAIL = format('packet %s, batch %s.', NEW.lot_id, NEW.batch_id);
    END IF;
    IF l.place <> 'SAFE' THEN
        RAISE EXCEPTION 'OLD_GOLD_NOT_IN_SAFE' USING ERRCODE = 'CFG10', DETAIL = format('packet %s is %s.', l.lot_no, l.place);
    END IF;
    -- In the safe = weighed and found, so this row always exists.
    SELECT c.gross_wt, c.fine_wt INTO STRICT NEW.gross_wt, NEW.fine_wt
    FROM oldgold.lot_check c WHERE c.lot_id = l.id AND c.found ORDER BY c.check_no DESC LIMIT 1;
    NEW.amount := l.amount;
    UPDATE oldgold.lot SET place = 'SENT' WHERE id = l.id;
    INSERT INTO oldgold.lot_move (lot_id, from_place, to_place, batch_id, moved_at, moved_by) VALUES (l.id, 'SAFE', 'SENT', b.id, b.sent_at, b.sent_by);
    RETURN NEW;
END;
$$;
CREATE TRIGGER trg_batch_lot_guard BEFORE INSERT ON oldgold.batch_lot
    FOR EACH ROW EXECUTE FUNCTION oldgold.guard_batch_lot();

-- At COMMIT: a batch without a packet is no batch.
CREATE FUNCTION oldgold.check_batch()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM oldgold.batch_lot x WHERE x.batch_id = NEW.id) THEN
        RAISE EXCEPTION 'OLD_GOLD_BATCH_INVALID' USING ERRCODE = 'CFG11', DETAIL = format('batch %s has no packet.', NEW.batch_no);
    END IF;
    RETURN NULL;
END;
$$;
CREATE CONSTRAINT TRIGGER trg_batch_check AFTER INSERT ON oldgold.batch
    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION oldgold.check_batch();

-- 7. What became of a batch: worked out from its packets, once.
CREATE FUNCTION oldgold.guard_batch_result()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
BEGIN
    NEW.done_by := oldgold.sender();
    PERFORM 1 FROM oldgold.batch b WHERE b.id = NEW.batch_id FOR UPDATE; -- two results at once: the second waits, then sees the first
    IF EXISTS (SELECT 1 FROM oldgold.batch_result r WHERE r.batch_id = NEW.batch_id) THEN
        RAISE EXCEPTION 'OLD_GOLD_BATCH_DONE' USING ERRCODE = 'CFG12', DETAIL = format('batch %s has a result.', NEW.batch_id);
    END IF;
    SELECT COALESCE(sum(x.fine_wt), 0) INTO NEW.expected_fine_wt FROM oldgold.batch_lot x WHERE x.batch_id = NEW.batch_id;
    NEW.fine_wt := round(NEW.bar_wt * NEW.touch_percent / 100, 3); -- NULL without a bar
    NEW.loss_wt := NEW.expected_fine_wt - NEW.fine_wt;
    NEW.done_at := clock_timestamp();
    RETURN NEW;
END;
$$;
CREATE TRIGGER trg_batch_result_guard BEFORE INSERT ON oldgold.batch_result
    FOR EACH ROW EXECUTE FUNCTION oldgold.guard_batch_result();

CREATE FUNCTION oldgold.finish_batch()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
DECLARE
    v_to VARCHAR(10) := CASE NEW.outcome WHEN 'BACK' THEN 'COUNTER' ELSE NEW.outcome END;
    v_id BIGINT;
BEGIN
    PERFORM 1 FROM oldgold.lot l JOIN oldgold.batch_lot x ON x.lot_id = l.id WHERE x.batch_id = NEW.batch_id ORDER BY l.id FOR UPDATE OF l;
    UPDATE oldgold.lot SET place = v_to WHERE id IN (SELECT x.lot_id FROM oldgold.batch_lot x WHERE x.batch_id = NEW.batch_id);
    INSERT INTO oldgold.lot_move (lot_id, from_place, to_place, batch_id, moved_at, moved_by)
    SELECT x.lot_id, 'SENT', v_to, NEW.batch_id, NEW.done_at, NEW.done_by FROM oldgold.batch_lot x WHERE x.batch_id = NEW.batch_id ORDER BY x.lot_id;

    IF NEW.outcome = 'MELTED' THEN
        -- The bar: worth what the shop gave for its packets. LEAST: a tiny bar must not overflow the rate's column.
        INSERT INTO oldgold.lot (branch_id, batch_id, lot_no, taken_on, taken_at, taken_by, description, metal_type,
                                 gross_wt, less_wt, net_wt, touch_percent, fine_wt, rate_per_gram, amount)
        SELECT b.branch_id, b.id, b.batch_no || '-BAR', NEW.business_day, NEW.done_at, NEW.done_by, 'Bar', b.metal_type,
               NEW.bar_wt, 0, NEW.bar_wt, NEW.touch_percent, NEW.fine_wt,
               LEAST(COALESCE(round(s.amount / NULLIF(NEW.fine_wt, 0), 4), 0), 99999999), s.amount
        FROM oldgold.batch b CROSS JOIN (SELECT sum(x.amount) AS amount FROM oldgold.batch_lot x WHERE x.batch_id = NEW.batch_id) s
        WHERE b.id = NEW.batch_id
        RETURNING id INTO v_id;
        INSERT INTO oldgold.lot_move (lot_id, from_place, to_place, batch_id, moved_at, moved_by)
        VALUES (v_id, NULL, 'COUNTER', NEW.batch_id, NEW.done_at, NEW.done_by);
    END IF;
    RETURN NULL;
END;
$$;
CREATE TRIGGER trg_batch_result_finish AFTER INSERT ON oldgold.batch_result
    FOR EACH ROW EXECUTE FUNCTION oldgold.finish_batch();

-- 8. A packet or bar taken out of the safe for something else.
CREATE FUNCTION oldgold.guard_use()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
DECLARE
    l oldgold.lot%ROWTYPE;
BEGIN
    NEW.used_by := oldgold.sender();
    NEW.used_at := clock_timestamp();
    SELECT * INTO l FROM oldgold.lot WHERE id = NEW.lot_id FOR UPDATE;
    IF l.id IS NULL THEN RETURN NEW; END IF; -- the foreign key refuses it
    IF l.place <> 'SAFE' THEN
        RAISE EXCEPTION 'OLD_GOLD_NOT_IN_SAFE' USING ERRCODE = 'CFG10', DETAIL = format('packet %s is %s.', l.lot_no, l.place);
    END IF;
    UPDATE oldgold.lot SET place = 'USED' WHERE id = l.id;
    INSERT INTO oldgold.lot_move (lot_id, from_place, to_place, moved_at, moved_by) VALUES (l.id, 'SAFE', 'USED', NEW.used_at, NEW.used_by);
    RETURN NEW;
END;
$$;
CREATE TRIGGER trg_lot_use_guard BEFORE INSERT ON oldgold.lot_use
    FOR EACH ROW EXECUTE FUNCTION oldgold.guard_use();

-- 9. Two functions of 130 learn the new places. A void of a bill whose gold is gone is refused.
CREATE OR REPLACE FUNCTION oldgold.give_back()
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
        IF l.place NOT IN ('COUNTER', 'SAFE', 'RETURNED') THEN
            RAISE EXCEPTION 'OLD_GOLD_VOID_GONE' USING ERRCODE = 'CFG09', DETAIL = format('packet %s is %s.', l.lot_no, l.place);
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

--    A packet that is gone can't be weighed; a bar's difference is valued by weight.
CREATE OR REPLACE FUNCTION oldgold.guard_check()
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
    IF l.place NOT IN ('COUNTER', 'SAFE', 'MISSING') THEN
        RAISE EXCEPTION 'OLD_GOLD_GONE' USING ERRCODE = 'CFG08', DETAIL = format('packet %s is %s.', l.lot_no, l.place);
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
        -- A bar's rate is what its packets cost, divided by its fine weight, so it is rounded: fine x rate would miss the amount
        -- by some paise although the weights agree. For a bar only the difference in weight is valued.
        NEW.diff_amount   := CASE WHEN l.batch_id IS NULL THEN round(NEW.fine_wt * l.rate_per_gram, 2) - l.amount
                                  ELSE round((NEW.fine_wt - l.fine_wt) * l.rate_per_gram, 2) END;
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

-- 10. D17, as in 130. AppRoleCheck lists the same rights.
REVOKE UPDATE, DELETE ON oldgold.batch, oldgold.batch_lot, oldgold.batch_result, oldgold.lot_use FROM caratflow_app;
REVOKE EXECUTE ON ALL ROUTINES IN SCHEMA oldgold FROM PUBLIC;

-- 11. The evening summary (D23) tells each of the three once.
ALTER TABLE summary.day_item DROP CONSTRAINT ck_day_item_kind;
ALTER TABLE summary.day_item ADD CONSTRAINT ck_day_item_kind
    CHECK (kind IN ('BILL', 'VOID', 'CLOSING', 'COUNT', 'ESTIMATE', 'RECEIPT', 'OPENING', 'WEIGHING', 'SENT_OUT', 'GOLD_BACK', 'GOLD_USED'));

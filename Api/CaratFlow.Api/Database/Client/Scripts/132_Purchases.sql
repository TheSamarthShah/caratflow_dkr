-- ============================================================================
-- Purchases (D27), step 1: the supplier's bill, the pieces tagged from it, and what the shop owes the supplier.
--
--     purchase.bill           a supplier's bill as it stands on the paper, with our own number PPPP/PYYYY/NNNNNN
--     purchase.bill_line      its lines: so many pieces of one category and purity, their weights and their price
--     purchase.bill_cancel    a bill taken back, with a reason: only while no piece of it was ever tagged
--     purchase.line_close     a line that can't be tagged completely, closed with a reason
--     purchase.account_entry  the supplier's account, one row per change. + the shop owes more. The balance is ALWAYS the sum
--     inventory.tag.purchase_line_id   the line a piece was tagged from; NULL for every tag without a bill
--
-- THE POINT: a line counts down. Every tag made from it takes one piece and its net weight, under the line's row lock, so two people
-- can't both tag the last piece, and a piece that never got a tag stays visible until somebody says why.
--
-- COST. The trigger gives each piece its share of the line's price by net weight: the share up to and including it, minus what was
-- given out before; the last piece takes the rest. So the costs of a complete line add up to its price to the paisa. (Rounding each
-- piece alone would leave paise over on a big tray.) GST is not in it: CA question in D27.
--
-- This account is not the customer's (ledger.account_entry, 124), although one party can be both: what the shop owes a wholesaler
-- must never look like his credit at the counter.
--
-- WHO WRITES WHAT: caratflow_app adds bills, lines, cancels and closes. Numbers, names, touch, net and fine weights, GST kind, the
-- account and a linked tag's supplier and cost are written by the SECURITY DEFINER triggers here (such a function runs with its
-- owner's rights, so it may write what the app login may not).
--
-- Errors (class 'CF', mapped by PostgresErrorMap):
--     CFB01 PURCHASE_APPEND_ONLY       409  UPDATE, DELETE or TRUNCATE
--     CFB02 PURCHASE_ROLE_NOT_ALLOWED  403  by a role other than OWNER, ADMIN, MANAGER
--     CFB03 PURCHASE_BILL_INVALID      409  no lines, lines that don't add up, a line added later, a party that is no supplier here
--     CFB04 PURCHASE_LINE_FULL         409  more pieces or weight tagged than the line has
--     CFB05 PURCHASE_LINE_CLOSED       409  the line is closed or its bill cancelled, or a line with nothing left is closed
--     CFB06 PURCHASE_HAS_TAGS          409  a cancel of a bill from which a piece was tagged
--     CFB07 PURCHASE_TAG_MISMATCH      409  a tag of another branch, category or purity than its line, or a changed link
--     CFB08 PURCHASE_BILL_EXISTS       409  the supplier's bill number is stored already for that financial year
--
-- LOCKS. A bill: the supplier's row, then the number series. A new tag: the line, then (in the API) the tag number series. An edit of
-- a tag: the tag, then its line. A cancel: the bill's lines by id, then the supplier. Nobody holds a line and waits for a tag.
--
-- Backward compatible (AGENTS.md): new tables, a nullable column, a wider CHECK, and two in-use guards of 110 that look at one
-- more table.
-- ============================================================================

-- 1. Bills.
CREATE TABLE purchase.bill_number_series (
    branch_id   BIGINT   NOT NULL REFERENCES core.branches(id),
    fiscal_year SMALLINT NOT NULL CHECK (fiscal_year BETWEEN 2020 AND 2100),
    last_no     INTEGER  NOT NULL CHECK (last_no BETWEEN 1 AND 999999),
    PRIMARY KEY (branch_id, fiscal_year)
);

CREATE TABLE purchase.bill (
    id                   BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    branch_id            BIGINT         NOT NULL REFERENCES core.branches(id),
    bill_no              VARCHAR(17)    NOT NULL UNIQUE,  -- MAIN/P2627/000001: set by the guard
    save_key             UUID           NOT NULL UNIQUE,  -- made by the browser: a repeat after a lost answer
    business_day         DATE           NOT NULL,         -- the Indian day it was entered, from the API's clock
    supplier_id          BIGINT         NOT NULL REFERENCES core.parties(id),
    supplier_name        VARCHAR(200)   NOT NULL,         -- as it was: a later edit of the party changes no bill
    supplier_gstin       VARCHAR(15),
    supplier_bill_no     VARCHAR(40)    NOT NULL CHECK (btrim(supplier_bill_no) <> ''),
    supplier_bill_key    VARCHAR(40)    NOT NULL,         -- letters and digits only, in capitals: 'A-12/26' = 'a 12 26'
    supplier_bill_year   SMALLINT       NOT NULL,         -- financial year of the paper's date
    supplier_bill_date   DATE           NOT NULL,
    pay_by               DATE,
    goods_amount         NUMERIC(14, 2) NOT NULL CHECK (goods_amount > 0),       -- the lines
    other_amount         NUMERIC(14, 2) NOT NULL DEFAULT 0 CHECK (other_amount >= 0), -- hallmarking, freight: not in a piece's cost
    gst_amount           NUMERIC(14, 2) NOT NULL DEFAULT 0 CHECK (gst_amount >= 0),   -- as on the paper, never "corrected"
    gst_kind             VARCHAR(5)     NOT NULL CHECK (gst_kind IN ('NONE', 'INTRA', 'INTER')), -- INTRA: half CGST, half SGST
    round_off            NUMERIC(14, 2) NOT NULL DEFAULT 0 CHECK (abs(round_off) <= 10),
    total_amount         NUMERIC(14, 2) NOT NULL CHECK (total_amount > 0),
    note                 VARCHAR(200),
    created_at           TIMESTAMPTZ    NOT NULL,
    created_by           VARCHAR(60)    NOT NULL REFERENCES core.users(id),
    CONSTRAINT ck_purchase_bill_total CHECK (total_amount = goods_amount + other_amount + gst_amount + round_off),
    CONSTRAINT ck_purchase_bill_gst CHECK ((gst_amount = 0) = (gst_kind = 'NONE')),
    CONSTRAINT ck_purchase_bill_days CHECK (supplier_bill_date <= business_day AND (pay_by IS NULL OR pay_by >= supplier_bill_date))
);
CREATE INDEX idx_purchase_bill_day      ON purchase.bill (branch_id, business_day);
CREATE INDEX idx_purchase_bill_supplier ON purchase.bill (supplier_id, supplier_bill_key);

CREATE TABLE purchase.bill_line (
    id              BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    bill_id         BIGINT         NOT NULL REFERENCES purchase.bill(id),
    line_no         SMALLINT       NOT NULL CHECK (line_no > 0),
    category_id     BIGINT         NOT NULL REFERENCES inventory.item_category(id),
    purity_id       BIGINT         NOT NULL REFERENCES core.metal_purities(id),
    metal_type      VARCHAR(20)    NOT NULL,               -- this and touch: from the purity, by the guard
    touch_percent   NUMERIC(6, 3)  NOT NULL,
    pieces          INTEGER        NOT NULL CHECK (pieces BETWEEN 1 AND 10000),
    gross_wt        NUMERIC(12, 3) NOT NULL CHECK (gross_wt > 0),
    stone_wt        NUMERIC(12, 3) NOT NULL DEFAULT 0 CHECK (stone_wt >= 0),
    net_wt          NUMERIC(12, 3) NOT NULL CHECK (net_wt > 0),
    fine_wt         NUMERIC(12, 3) NOT NULL,               -- what is in the pieces
    -- What the supplier charges, wastage included: 94 for 91.6 gold with 2.4 wastage. Kept for the fine gold balance (step 4).
    charged_percent NUMERIC(6, 3)  NOT NULL CHECK (charged_percent > 0 AND charged_percent <= 150),
    charged_fine_wt NUMERIC(12, 3) NOT NULL,
    rate_per_gram   NUMERIC(12, 4) CHECK (rate_per_gram > 0), -- per gram of charged fine metal; NULL: only the amount is known
    extra_amount    NUMERIC(14, 2) NOT NULL DEFAULT 0 CHECK (extra_amount >= 0), -- stones and making of this line
    amount          NUMERIC(14, 2) NOT NULL CHECK (amount > 0),
    CONSTRAINT ck_purchase_line_net     CHECK (net_wt = gross_wt - stone_wt),
    CONSTRAINT ck_purchase_line_fine    CHECK (fine_wt = round(net_wt * touch_percent / 100, 3)),
    CONSTRAINT ck_purchase_line_charged CHECK (charged_fine_wt = round(net_wt * charged_percent / 100, 3)),
    CONSTRAINT ck_purchase_line_amount  CHECK (rate_per_gram IS NULL OR amount = round(charged_fine_wt * rate_per_gram, 2) + extra_amount),
    UNIQUE (bill_id, line_no)
);
CREATE INDEX idx_purchase_line_purity   ON purchase.bill_line (purity_id);
CREATE INDEX idx_purchase_line_category ON purchase.bill_line (category_id);

CREATE TABLE purchase.bill_cancel (
    bill_id      BIGINT       PRIMARY KEY REFERENCES purchase.bill(id),
    business_day DATE         NOT NULL,
    reason       VARCHAR(200) NOT NULL CHECK (btrim(reason) <> ''),
    cancelled_at TIMESTAMPTZ  NOT NULL,
    cancelled_by VARCHAR(60)  NOT NULL REFERENCES core.users(id)
);
CREATE INDEX idx_purchase_cancel_day ON purchase.bill_cancel (business_day);

CREATE TABLE purchase.line_close (
    line_id      BIGINT         PRIMARY KEY REFERENCES purchase.bill_line(id),
    business_day DATE           NOT NULL,
    reason       VARCHAR(200)   NOT NULL CHECK (btrim(reason) <> ''),
    left_pieces  INTEGER        NOT NULL CHECK (left_pieces > 0),  -- set by the guard
    left_net_wt  NUMERIC(12, 3) NOT NULL,
    closed_at    TIMESTAMPTZ    NOT NULL,
    closed_by    VARCHAR(60)    NOT NULL REFERENCES core.users(id)
);
CREATE INDEX idx_purchase_close_day ON purchase.line_close (business_day);

-- 2. The supplier's account. Payments, returns and opening balances come with later steps: they widen the CHECK on kind.
CREATE TABLE purchase.account_entry (
    id           BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    supplier_id  BIGINT         NOT NULL REFERENCES core.parties(id),
    branch_id    BIGINT         NOT NULL REFERENCES core.branches(id),
    business_day DATE           NOT NULL,
    kind         VARCHAR(15)    NOT NULL CHECK (kind IN ('BILL', 'BILL_CANCEL')),
    amount       NUMERIC(14, 2) NOT NULL CHECK (amount <> 0),
    bill_id      BIGINT         REFERENCES purchase.bill(id),
    created_at   TIMESTAMPTZ    NOT NULL,
    created_by   VARCHAR(60)    NOT NULL REFERENCES core.users(id),
    CONSTRAINT ck_purchase_account_kind CHECK (CASE kind
        WHEN 'BILL'        THEN bill_id IS NOT NULL AND amount > 0
        WHEN 'BILL_CANCEL' THEN bill_id IS NOT NULL AND amount < 0
        ELSE TRUE END)
);
CREATE INDEX idx_purchase_account_supplier ON purchase.account_entry (supplier_id, id) INCLUDE (amount);
CREATE UNIQUE INDEX ux_purchase_account_bill ON purchase.account_entry (bill_id, kind) WHERE bill_id IS NOT NULL;

-- 3. Append-only, for every login.
CREATE FUNCTION purchase.append_only()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'PURCHASE_APPEND_ONLY' USING ERRCODE = 'CFB01',
        DETAIL = format('%s.%s is append-only: %s is not allowed.', TG_TABLE_SCHEMA, TG_TABLE_NAME, TG_OP);
END;
$$;

DO $$
DECLARE
    t TEXT;
BEGIN
    FOREACH t IN ARRAY ARRAY['bill', 'bill_line', 'bill_cancel', 'line_close', 'account_entry'] LOOP
        EXECUTE format('CREATE TRIGGER trg_%1$s_append_only BEFORE UPDATE OR DELETE ON purchase.%1$I
                        FOR EACH ROW EXECUTE FUNCTION purchase.append_only()', t);
        EXECUTE format('CREATE TRIGGER trg_%1$s_no_truncate BEFORE TRUNCATE ON purchase.%1$I
                        FOR EACH STATEMENT EXECUTE FUNCTION purchase.append_only()', t);
    END LOOP;
END $$;

-- 4. The acting user, if they may enter purchases.
CREATE FUNCTION purchase.buyer()
RETURNS VARCHAR LANGUAGE plpgsql STABLE SET search_path = pg_catalog, pg_temp AS $$
DECLARE
    v_user VARCHAR(60) := NULLIF(current_setting('app.current_user_id', true), '');
BEGIN
    IF NOT EXISTS (SELECT 1 FROM core.users u WHERE u.id = v_user AND u.is_active AND u.role IN ('OWNER', 'ADMIN', 'MANAGER')) THEN
        RAISE EXCEPTION 'PURCHASE_ROLE_NOT_ALLOWED' USING ERRCODE = 'CFB02', DETAIL = 'purchases.';
    END IF;
    RETURN v_user;
END;
$$;

-- 5. A new bill: the supplier as they are now, no second bill of the same number, our number, the GST kind.
CREATE FUNCTION purchase.guard_bill()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
DECLARE
    p        RECORD;
    v_prefix TEXT;
    v_state  TEXT;
    v_year   SMALLINT := EXTRACT(YEAR FROM NEW.business_day - INTERVAL '3 months');
    v_no     INTEGER;
    v_first  TEXT;
BEGIN
    NEW.created_by := purchase.buyer();
    NEW.created_at := clock_timestamp();
    SELECT r.invoice_prefix, r.state_code INTO v_prefix, v_state FROM core.branches r WHERE r.id = NEW.branch_id;

    -- The supplier's row lock: two people entering the same paper bill come one after the other.
    SELECT x.name, x.gstin, x.is_supplier, x.is_active, x.branch_id INTO p FROM core.parties x WHERE x.id = NEW.supplier_id FOR NO KEY UPDATE;
    IF p.name IS NULL OR NOT p.is_supplier OR NOT p.is_active OR (p.branch_id IS NOT NULL AND p.branch_id <> NEW.branch_id) THEN
        RAISE EXCEPTION 'PURCHASE_BILL_INVALID' USING ERRCODE = 'CFB03', DETAIL = format('party %s is no supplier of this branch.', NEW.supplier_id);
    END IF;
    NEW.supplier_name := p.name;
    NEW.supplier_gstin := NULLIF(btrim(COALESCE(p.gstin, '')), '');
    IF NEW.gst_amount > 0 AND NEW.supplier_gstin IS NULL THEN
        RAISE EXCEPTION 'PURCHASE_BILL_INVALID' USING ERRCODE = 'CFB03', DETAIL = 'GST on a bill of a supplier without a GSTIN.';
    END IF;
    NEW.gst_kind := CASE WHEN NEW.gst_amount = 0 THEN 'NONE' WHEN left(NEW.supplier_gstin, 2) = v_state THEN 'INTRA' ELSE 'INTER' END;

    NEW.supplier_bill_no := btrim(NEW.supplier_bill_no);
    -- A number without a single letter or digit keeps its own characters.
    NEW.supplier_bill_key := COALESCE(NULLIF(regexp_replace(upper(NEW.supplier_bill_no), '[^[:alnum:]]', '', 'g'), ''), NEW.supplier_bill_no);
    NEW.supplier_bill_year := EXTRACT(YEAR FROM NEW.supplier_bill_date - INTERVAL '3 months');
    SELECT b.bill_no INTO v_first FROM purchase.bill b
    WHERE b.supplier_id = NEW.supplier_id AND b.supplier_bill_key = NEW.supplier_bill_key AND b.supplier_bill_year = NEW.supplier_bill_year
      AND NOT EXISTS (SELECT 1 FROM purchase.bill_cancel c WHERE c.bill_id = b.id) LIMIT 1;
    IF v_first IS NOT NULL THEN
        RAISE EXCEPTION 'PURCHASE_BILL_EXISTS' USING ERRCODE = 'CFB08', DETAIL = format('stored as %s.', v_first);
    END IF;

    INSERT INTO purchase.bill_number_series AS s (branch_id, fiscal_year, last_no) VALUES (NEW.branch_id, v_year, 1)
    ON CONFLICT (branch_id, fiscal_year) DO UPDATE SET last_no = s.last_no + 1 RETURNING s.last_no INTO v_no;
    NEW.bill_no := COALESCE(v_prefix, left(NEW.branch_id::text, 4)) || '/P' || lpad((v_year % 100)::text, 2, '0') || lpad(((v_year + 1) % 100)::text, 2, '0')
                   || '/' || lpad(v_no::text, 6, '0');
    RETURN NEW;
END;
$$;
CREATE TRIGGER trg_bill_guard BEFORE INSERT ON purchase.bill
    FOR EACH ROW EXECUTE FUNCTION purchase.guard_bill();

-- 6. A line: only in the bill's own transaction; touch and calculated weights from here.
CREATE FUNCTION purchase.guard_bill_line()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
DECLARE
    v_metal TEXT;
BEGIN
    -- xmin = the transaction that wrote the bill (explained in 116).
    IF NOT EXISTS (SELECT 1 FROM purchase.bill b WHERE b.id = NEW.bill_id AND b.xmin::text::bigint = pg_current_xact_id()::text::bigint % 4294967296) THEN
        RAISE EXCEPTION 'PURCHASE_BILL_INVALID' USING ERRCODE = 'CFB03', DETAIL = format('a line added to bill %s later.', NEW.bill_id);
    END IF;
    -- FOR SHARE: the purity's touch can't change between this copy and our commit (then the in-use guard below protects it).
    SELECT m.metal_type, m.touch_percent INTO NEW.metal_type, NEW.touch_percent FROM core.metal_purities m WHERE m.id = NEW.purity_id FOR SHARE;
    SELECT c.metal_type INTO v_metal FROM inventory.item_category c WHERE c.id = NEW.category_id FOR SHARE;
    IF v_metal IS DISTINCT FROM NEW.metal_type THEN
        RAISE EXCEPTION 'PURCHASE_BILL_INVALID' USING ERRCODE = 'CFB03', DETAIL = format('line %s: category and purity are of different metals.', NEW.line_no);
    END IF;
    NEW.net_wt := NEW.gross_wt - NEW.stone_wt;
    NEW.fine_wt := round(NEW.net_wt * NEW.touch_percent / 100, 3);
    NEW.charged_percent := COALESCE(NEW.charged_percent, NEW.touch_percent);
    NEW.charged_fine_wt := round(NEW.net_wt * NEW.charged_percent / 100, 3);
    RETURN NEW;
END;
$$;
CREATE TRIGGER trg_bill_line_guard BEFORE INSERT ON purchase.bill_line
    FOR EACH ROW EXECUTE FUNCTION purchase.guard_bill_line();

-- The account row belongs to the bill, so no code path can forget it.
CREATE FUNCTION purchase.write_bill_entry()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
BEGIN
    INSERT INTO purchase.account_entry (supplier_id, branch_id, business_day, kind, amount, bill_id, created_at, created_by)
    VALUES (NEW.supplier_id, NEW.branch_id, NEW.business_day, 'BILL', NEW.total_amount, NEW.id, NEW.created_at, NEW.created_by);
    RETURN NULL;
END;
$$;
CREATE TRIGGER trg_bill_entry AFTER INSERT ON purchase.bill
    FOR EACH ROW EXECUTE FUNCTION purchase.write_bill_entry();

-- At COMMIT: the lines are there and add up.
CREATE FUNCTION purchase.check_bill()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
BEGIN
    IF NEW.goods_amount IS DISTINCT FROM (SELECT sum(l.amount) FROM purchase.bill_line l WHERE l.bill_id = NEW.id) THEN
        RAISE EXCEPTION 'PURCHASE_BILL_INVALID' USING ERRCODE = 'CFB03', DETAIL = format('bill %s: the lines do not add up to %s.', NEW.bill_no, NEW.goods_amount);
    END IF;
    RETURN NULL;
END;
$$;
CREATE CONSTRAINT TRIGGER trg_bill_check AFTER INSERT ON purchase.bill
    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION purchase.check_bill();

-- 7. The link of a tag.
ALTER TABLE inventory.tag ADD COLUMN purchase_line_id BIGINT REFERENCES purchase.bill_line(id);
CREATE INDEX idx_inventory_tag_purchase_line ON inventory.tag (purchase_line_id) WHERE purchase_line_id IS NOT NULL;

CREATE FUNCTION purchase.guard_tag()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
DECLARE
    l      purchase.bill_line%ROWTYPE;
    b      purchase.bill%ROWTYPE;
    v_no   INTEGER;
    v_net  NUMERIC;
    v_cost NUMERIC;
BEGIN
    IF TG_OP = 'UPDATE' AND (NEW.purchase_line_id IS DISTINCT FROM OLD.purchase_line_id OR NEW.category_id <> OLD.category_id
                             OR NEW.purity_id <> OLD.purity_id OR NEW.supplier_id IS DISTINCT FROM OLD.supplier_id) THEN
        RAISE EXCEPTION 'PURCHASE_TAG_MISMATCH' USING ERRCODE = 'CFB07', DETAIL = format('tag %s: bill, category, purity and supplier stay.', OLD.tag_no);
    END IF;

    -- Everybody who tags from this line, or corrects such a weight, queues here. The statements below then see what they did.
    SELECT * INTO l FROM purchase.bill_line WHERE id = NEW.purchase_line_id FOR UPDATE;
    IF l.id IS NULL THEN RETURN NEW; END IF; -- the foreign key refuses it
    SELECT count(*), COALESCE(sum(t.net_wt), 0), COALESCE(sum(t.cost_amount), 0) INTO v_no, v_net, v_cost
    FROM inventory.tag t WHERE t.purchase_line_id = l.id AND t.id <> NEW.id;

    IF TG_OP = 'INSERT' THEN
        SELECT * INTO b FROM purchase.bill WHERE id = l.bill_id;
        IF b.branch_id <> NEW.branch_id OR l.category_id <> NEW.category_id OR l.purity_id <> NEW.purity_id THEN
            RAISE EXCEPTION 'PURCHASE_TAG_MISMATCH' USING ERRCODE = 'CFB07', DETAIL = format('the tag differs from line %s of %s.', l.line_no, b.bill_no);
        END IF;
        IF EXISTS (SELECT 1 FROM purchase.bill_cancel c WHERE c.bill_id = b.id) OR EXISTS (SELECT 1 FROM purchase.line_close c WHERE c.line_id = l.id) THEN
            RAISE EXCEPTION 'PURCHASE_LINE_CLOSED' USING ERRCODE = 'CFB05', DETAIL = format('line %s of %s is closed.', l.line_no, b.bill_no);
        END IF;
        NEW.supplier_id := b.supplier_id;
        NEW.cost_amount := CASE WHEN v_no + 1 >= l.pieces THEN GREATEST(l.amount - v_cost, 0)
                                ELSE GREATEST(LEAST(round(l.amount * (v_net + NEW.net_wt) / l.net_wt, 2), l.amount) - v_cost, 0) END;
    ELSE
        -- A corrected weight gets its cost worked out again: else 25 g typed for 5 g would keep five times the cost for good.
        NEW.cost_amount := CASE WHEN v_no + 1 >= l.pieces THEN GREATEST(l.amount - v_cost, 0)
                                ELSE GREATEST(LEAST(round(l.amount * NEW.net_wt / l.net_wt, 2), l.amount - v_cost), 0) END;
    END IF;

    -- A tray is weighed once, its pieces one by one: every weighing may be 0.010 g off, so that much per piece is allowed.
    IF v_no + 1 > l.pieces OR v_net + NEW.net_wt > l.net_wt + 0.010 * l.pieces THEN
        RAISE EXCEPTION 'PURCHASE_LINE_FULL' USING ERRCODE = 'CFB04',
            DETAIL = format('line %s: %s of %s pieces and %s of %s g are tagged.', l.line_no, v_no, l.pieces, v_net, l.net_wt);
    END IF;
    RETURN NEW;
END;
$$;
-- WHEN is checked before the function is called: tags without a bill, and changes of status or branch, cost nothing.
CREATE TRIGGER trg_tag_purchase_insert BEFORE INSERT ON inventory.tag
    FOR EACH ROW WHEN (NEW.purchase_line_id IS NOT NULL) EXECUTE FUNCTION purchase.guard_tag();
CREATE TRIGGER trg_tag_purchase_update BEFORE UPDATE ON inventory.tag
    FOR EACH ROW WHEN (NEW.purchase_line_id IS DISTINCT FROM OLD.purchase_line_id
        OR (OLD.purchase_line_id IS NOT NULL AND (NEW.net_wt, NEW.category_id, NEW.purity_id, NEW.supplier_id)
            IS DISTINCT FROM (OLD.net_wt, OLD.category_id, OLD.purity_id, OLD.supplier_id)))
    EXECUTE FUNCTION purchase.guard_tag();

-- 8. A line closed although pieces are left.
CREATE FUNCTION purchase.guard_close()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
DECLARE
    l     purchase.bill_line%ROWTYPE;
    v_no  INTEGER;
    v_net NUMERIC;
BEGIN
    NEW.closed_by := purchase.buyer();
    NEW.closed_at := clock_timestamp();
    SELECT * INTO l FROM purchase.bill_line WHERE id = NEW.line_id FOR UPDATE;
    IF l.id IS NULL THEN RETURN NEW; END IF; -- the foreign key refuses it
    SELECT count(*), COALESCE(sum(t.net_wt), 0) INTO v_no, v_net FROM inventory.tag t WHERE t.purchase_line_id = l.id;
    IF v_no >= l.pieces OR EXISTS (SELECT 1 FROM purchase.line_close c WHERE c.line_id = l.id)
       OR EXISTS (SELECT 1 FROM purchase.bill_cancel c WHERE c.bill_id = l.bill_id) THEN
        RAISE EXCEPTION 'PURCHASE_LINE_CLOSED' USING ERRCODE = 'CFB05', DETAIL = format('line %s has nothing left to close.', l.line_no);
    END IF;
    NEW.left_pieces := l.pieces - v_no;
    NEW.left_net_wt := l.net_wt - v_net;
    RETURN NEW;
END;
$$;
CREATE TRIGGER trg_line_close_guard BEFORE INSERT ON purchase.line_close
    FOR EACH ROW EXECUTE FUNCTION purchase.guard_close();

-- 9. A bill cancelled: nothing of it was tagged. Its account row is taken back by the opposite one.
CREATE FUNCTION purchase.guard_cancel()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
DECLARE
    b purchase.bill%ROWTYPE;
BEGIN
    NEW.cancelled_by := purchase.buyer();
    NEW.cancelled_at := clock_timestamp();
    PERFORM 1 FROM purchase.bill_line l WHERE l.bill_id = NEW.bill_id ORDER BY l.id FOR UPDATE;
    IF EXISTS (SELECT 1 FROM inventory.tag t JOIN purchase.bill_line l ON l.id = t.purchase_line_id WHERE l.bill_id = NEW.bill_id) THEN
        RAISE EXCEPTION 'PURCHASE_HAS_TAGS' USING ERRCODE = 'CFB06', DETAIL = format('pieces of bill %s are tagged.', NEW.bill_id);
    END IF;
    SELECT * INTO b FROM purchase.bill WHERE id = NEW.bill_id;
    IF b.id IS NULL OR EXISTS (SELECT 1 FROM purchase.bill_cancel c WHERE c.bill_id = NEW.bill_id) THEN RETURN NEW; END IF; -- the keys refuse it
    PERFORM 1 FROM core.parties p WHERE p.id = b.supplier_id FOR NO KEY UPDATE; -- as for a bill: account rows of one supplier come in order
    INSERT INTO purchase.account_entry (supplier_id, branch_id, business_day, kind, amount, bill_id, created_at, created_by)
    VALUES (b.supplier_id, b.branch_id, NEW.business_day, 'BILL_CANCEL', -b.total_amount, b.id, NEW.cancelled_at, NEW.cancelled_by);
    RETURN NEW;
END;
$$;
CREATE TRIGGER trg_bill_cancel_guard BEFORE INSERT ON purchase.bill_cancel
    FOR EACH ROW EXECUTE FUNCTION purchase.guard_cancel();

-- 10. A purity's touch and a category's metal are locked by a purchase line too (110 looked at tags only): the pieces still to be
--     tagged must match their line.
CREATE OR REPLACE FUNCTION inventory.guard_purity_in_use()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
BEGIN
    IF (NEW.touch_percent IS DISTINCT FROM OLD.touch_percent OR NEW.metal_type IS DISTINCT FROM OLD.metal_type)
       AND (EXISTS (SELECT 1 FROM inventory.tag WHERE purity_id = OLD.id) OR EXISTS (SELECT 1 FROM purchase.bill_line WHERE purity_id = OLD.id)) THEN
        RAISE EXCEPTION 'PURITY_IN_USE' USING ERRCODE = 'CFS03',
            DETAIL = format('purity %s is used by tags or purchase bills: touch and metal are locked.', OLD.code);
    END IF;
    RETURN NEW;
END;
$$;

CREATE OR REPLACE FUNCTION inventory.guard_category_in_use()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
BEGIN
    IF NEW.metal_type IS DISTINCT FROM OLD.metal_type
       AND (EXISTS (SELECT 1 FROM inventory.tag WHERE category_id = OLD.id) OR EXISTS (SELECT 1 FROM purchase.bill_line WHERE category_id = OLD.id)) THEN
        RAISE EXCEPTION 'CATEGORY_IN_USE' USING ERRCODE = 'CFS04',
            DETAIL = format('category %s is used by tags or purchase bills: its metal is locked.', OLD.code);
    END IF;
    RETURN NEW;
END;
$$;

-- 11. D17: bills, lines, cancels and closes are added by the app; numbers and account only by the triggers. AppRoleCheck lists the same.
REVOKE INSERT, UPDATE, DELETE ON purchase.bill_number_series, purchase.account_entry FROM caratflow_app;
REVOKE UPDATE, DELETE ON purchase.bill, purchase.bill_line, purchase.bill_cancel, purchase.line_close FROM caratflow_app;
REVOKE EXECUTE ON ALL ROUTINES IN SCHEMA purchase FROM PUBLIC;

-- 12. The evening summary (D23) tells each of the three once. Their names need more than the ten letters of 123; a longer VARCHAR
--     only changes the catalogue, no row is written again.
ALTER TABLE summary.day_item DROP CONSTRAINT ck_day_item_kind;
ALTER TABLE summary.day_item ALTER COLUMN kind TYPE VARCHAR(20);
ALTER TABLE summary.day_item ADD CONSTRAINT ck_day_item_kind
    CHECK (kind IN ('BILL', 'VOID', 'CLOSING', 'COUNT', 'ESTIMATE', 'RECEIPT', 'OPENING', 'WEIGHING', 'SENT_OUT', 'GOLD_BACK', 'GOLD_USED',
                    'PURCHASE', 'PURCHASE_CANCEL', 'LINE_CLOSED'));

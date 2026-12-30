-- ============================================================================
-- Purchases (D27), step 3: what goes back to a supplier.
--
--     purchase.goods_return        pieces sent back, or billed and never received; our number PPPP/GYYYY/NNNNNN (G = goods). A wrong one is
--                                  taken back whole by one exact opposite that names the first (corrects_id), never by an edit.
--     purchase.goods_return_line   TAG: a tagged piece. UNTAGGED: pieces of a bill line that never got a tag. MISSING: pieces on the
--                                  bill that never arrived (a short-supply claim: no goods move, no scales).
--     purchase.goods_return_print  each time the paper was opened, as 134
--     purchase.credit_note         the SUPPLIER's credit note for a return, as on his paper; one valid note per return
--     purchase.money_back          money the supplier gave back, never more than the advance he holds; number PPPP/MYYYY/NNNNNN
--
-- SHARES. A tagged piece's share of the goods is its stored cost (132). Untagged pieces get theirs by the same formula, which lives in
-- purchase.goods_share now: guard_tag uses it too, so there is one formula. The GST on a bill is the whole paper's, hallmarking and
-- freight included, and those stay owed. So a piece's GST is worked out from goods + other, up to and including it, minus what valid
-- returns took before (their FULL share, not a lower agreed sum). So when all pieces are back, in whatever order, their goods are the
-- bill's goods and their GST is the GST on the goods, to the paisa. A return taken back leaves both sums again, as if never made.
--
-- WHO WRITES WHAT (D17): caratflow_app adds returns, lines, prints, notes and money back. Numbers, shares, weights of the books, the tag's
-- status, its movement and the account row are written by the SECURITY DEFINER triggers here.
--
-- Errors (class 'CF', mapped by PostgresErrorMap); CFB01 to CFB12 are in 132 and 134:
--     CFB13 SUPPLIER_RETURN_INVALID    409  a piece not in stock here, of another supplier or bill, a line added later, sums that differ
--     CFB14 SUPPLIER_RETURN_NO_PIECES  409  more untagged pieces than the bill line has left, or heavier than all of them
--     CFB15 SUPPLIER_SHARE_CHANGED     409  more than the share, or less without a reason
--     CFB16 SUPPLIER_RETURN_REASON     409  a weight that differs, or pieces that never came, without a reason
--     CFB17 CREDIT_NOTE_EXISTS         409  a second valid note, or a return with a valid note is taken back
--     CFB18 MONEY_BACK_TOO_MUCH        409  more than the advance the supplier holds
--
-- LOCKS, for everybody: branch (shared) → supplier or customer → cash locks → tags by id → bill lines by id → number series. Two things of
-- 132 change for it. guard_cancel locked the lines and then the supplier; a return of untagged pieces holds the supplier and waits
-- for a line, so a cancel takes the supplier first now (a bill's supplier never changes). And no return row names the bill line of a
-- TAGGED piece: the foreign key would lock that line, while a weight correction holds it and may wait for our tag. guard_tag locks its
-- line FOR NO KEY UPDATE now, which does not stand in the way of foreign keys at all.
--
-- Backward compatible (AGENTS.md): new tables, nullable columns, a column with a default, wider CHECKs, guards that look at more tables.
-- D27 says what the previous version shows. It can be started on this schema (AppRoleCheck learned that with 134).
-- ============================================================================

-- 1. Returns.
CREATE TABLE purchase.goods_return_number_series (
    branch_id   BIGINT   NOT NULL REFERENCES core.branches(id),
    fiscal_year SMALLINT NOT NULL CHECK (fiscal_year BETWEEN 2020 AND 2100),
    last_no     INTEGER  NOT NULL CHECK (last_no BETWEEN 1 AND 999999),
    PRIMARY KEY (branch_id, fiscal_year)
);

CREATE TABLE purchase.goods_return (
    id                BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    branch_id         BIGINT         NOT NULL REFERENCES core.branches(id),
    return_no         VARCHAR(17)    NOT NULL UNIQUE,   -- MAIN/G2627/000001: set by the guard
    save_key          UUID           NOT NULL UNIQUE,   -- made by the browser: a repeat after a lost answer
    business_day      DATE           NOT NULL,          -- the Indian day, from the API's clock
    supplier_id       BIGINT         NOT NULL REFERENCES core.parties(id),
    supplier_name     VARCHAR(200)   NOT NULL,          -- as they were: a later edit of the party changes no paper
    supplier_gstin    VARCHAR(15),
    supplier_phone    VARCHAR(20),
    supplier_address  TEXT,
    pieces            INTEGER        NOT NULL CHECK (pieces >= 0),          -- sent back
    missing_pieces    INTEGER        NOT NULL CHECK (missing_pieces >= 0),  -- claimed as never received
    goods_amount      NUMERIC(14, 2) NOT NULL CHECK (goods_amount >= 0),
    gst_amount        NUMERIC(14, 2) NOT NULL CHECK (gst_amount >= 0),
    total_amount      NUMERIC(14, 2) NOT NULL CHECK (total_amount > 0),     -- what comes off the account
    note              VARCHAR(200),
    corrects_id       BIGINT         UNIQUE REFERENCES purchase.goods_return(id), -- set: this row takes that return back
    seller_name       VARCHAR(200),                     -- the shop as it was, for the paper
    seller_legal_name VARCHAR(200),
    seller_address    TEXT,
    seller_phone      VARCHAR(20),
    seller_gstin      VARCHAR(15),
    created_at        TIMESTAMPTZ    NOT NULL,
    created_by        VARCHAR(60)    NOT NULL REFERENCES core.users(id),
    CONSTRAINT ck_goods_return_total  CHECK (total_amount = goods_amount + gst_amount),
    CONSTRAINT ck_goods_return_pieces CHECK (pieces + missing_pieces > 0),
    CONSTRAINT ck_goods_return_note   CHECK (corrects_id IS NULL OR btrim(COALESCE(note, '')) <> '')
);
CREATE INDEX idx_goods_return_day      ON purchase.goods_return (branch_id, business_day);
CREATE INDEX idx_goods_return_supplier ON purchase.goods_return (supplier_id);

CREATE TABLE purchase.goods_return_line (
    id                BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    return_id         BIGINT         NOT NULL REFERENCES purchase.goods_return(id),
    line_no           SMALLINT       NOT NULL CHECK (line_no > 0),
    kind              VARCHAR(10)    NOT NULL CHECK (kind IN ('TAG', 'UNTAGGED', 'MISSING')),
    tag_id            BIGINT         REFERENCES inventory.tag(id),
    bill_line_id      BIGINT         REFERENCES purchase.bill_line(id),  -- never for a TAG, see LOCKS
    bill_id           BIGINT         REFERENCES purchase.bill(id),       -- by the guard; NULL: a piece without a bill
    pieces            INTEGER        NOT NULL CHECK (pieces > 0),
    gross_wt          NUMERIC(12, 3) NOT NULL CHECK (gross_wt > 0),      -- off the scales; MISSING: as on the bill
    stone_wt          NUMERIC(12, 3) NOT NULL CHECK (stone_wt >= 0),
    net_wt            NUMERIC(12, 3) NOT NULL CHECK (net_wt > 0),
    expected_gross_wt NUMERIC(12, 3),                                    -- the tag's, or all that is left of the line; NULL: nobody knows
    counted_net_wt    NUMERIC(12, 3) NOT NULL,                           -- what the books take off: the tag's, or the bill line's
    share_goods       NUMERIC(14, 2),                                    -- of the bill; both NULL: a piece without a bill
    share_gst         NUMERIC(14, 2),
    goods_amount      NUMERIC(14, 2) NOT NULL CHECK (goods_amount >= 0), -- agreed with the supplier
    gst_amount        NUMERIC(14, 2) NOT NULL CHECK (gst_amount >= 0),
    reason            VARCHAR(200),
    -- As they were: a piece taken back may be edited again, the paper stays.
    tag_no            VARCHAR(20),
    huids             VARCHAR(200),
    category_name     VARCHAR(100)   NOT NULL,
    purity_code       VARCHAR(20)    NOT NULL,
    UNIQUE (return_id, line_no),
    UNIQUE (return_id, tag_id),
    UNIQUE (return_id, bill_line_id, kind),
    CONSTRAINT ck_goods_return_line_net   CHECK (net_wt = gross_wt - stone_wt),
    CONSTRAINT ck_goods_return_line_what  CHECK (CASE kind WHEN 'TAG' THEN tag_id IS NOT NULL AND bill_line_id IS NULL AND pieces = 1
                                                           ELSE tag_id IS NULL AND bill_line_id IS NOT NULL AND bill_id IS NOT NULL END),
    CONSTRAINT ck_goods_return_line_share CHECK (num_nonnulls(bill_id, share_goods, share_gst) IN (0, 3)),
    CONSTRAINT ck_goods_return_line_most  CHECK (share_goods IS NULL OR (goods_amount <= share_goods AND gst_amount <= share_gst)),
    -- One reason for whatever differs. 0.010 g per piece is what 132 allows a pair of scales.
    CONSTRAINT ck_goods_return_line_reason CHECK (btrim(COALESCE(reason, '')) <> '' OR (kind <> 'MISSING'
        AND COALESCE(abs(gross_wt - expected_gross_wt), 0) <= 0.010 * pieces
        AND COALESCE(goods_amount = share_goods AND gst_amount = share_gst, TRUE)))
);
CREATE INDEX idx_goods_return_line_tag  ON purchase.goods_return_line (tag_id) WHERE tag_id IS NOT NULL;
CREATE INDEX idx_goods_return_line_line ON purchase.goods_return_line (bill_line_id) WHERE bill_line_id IS NOT NULL;
CREATE INDEX idx_goods_return_line_bill ON purchase.goods_return_line (bill_id) WHERE bill_id IS NOT NULL;

CREATE TABLE purchase.goods_return_print (
    return_id  BIGINT       NOT NULL REFERENCES purchase.goods_return(id),
    copy_no    INTEGER      NOT NULL CHECK (copy_no >= 1),
    printed_at TIMESTAMPTZ  NOT NULL,
    printed_by VARCHAR(60)  NOT NULL REFERENCES core.users(id),
    PRIMARY KEY (return_id, copy_no)
);

-- The lines that count: those of a return that was not taken back. A VIEW is a stored query, so every place means the same by "valid".
CREATE VIEW purchase.valid_return_line AS
    SELECT x.* FROM purchase.goods_return_line x
    WHERE NOT EXISTS (SELECT 1 FROM purchase.goods_return c WHERE c.corrects_id = x.return_id);

-- 2. The supplier's credit note. One without a GSTIN gives no GST note: his written confirmation counts, with a number or a date.
CREATE TABLE purchase.credit_note (
    id              BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    return_id       BIGINT         NOT NULL REFERENCES purchase.goods_return(id),
    business_day    DATE           NOT NULL,                -- the day it was entered
    is_confirmation BOOLEAN        NOT NULL,                -- by the guard, from the return
    note_no         VARCHAR(40),
    note_key        VARCHAR(40),                            -- compared as a bill's number (132)
    note_date       DATE,
    taxable_amount  NUMERIC(14, 2) NOT NULL CHECK (taxable_amount > 0),
    gst_amount      NUMERIC(14, 2) NOT NULL CHECK (gst_amount >= 0),
    reason          VARCHAR(200),
    withdraws_id    BIGINT         UNIQUE REFERENCES purchase.credit_note(id), -- set: that note was typed wrong
    created_at      TIMESTAMPTZ    NOT NULL,
    created_by      VARCHAR(60)    NOT NULL REFERENCES core.users(id),
    CONSTRAINT ck_credit_note_paper  CHECK (CASE WHEN is_confirmation THEN gst_amount = 0 AND num_nonnulls(note_no, note_date) > 0
                                                 ELSE num_nonnulls(note_no, note_date) = 2 END),
    CONSTRAINT ck_credit_note_day    CHECK (note_date <= business_day),
    CONSTRAINT ck_credit_note_reason CHECK (withdraws_id IS NULL OR btrim(COALESCE(reason, '')) <> '')
);
CREATE INDEX idx_credit_note_return ON purchase.credit_note (return_id);
CREATE INDEX idx_credit_note_day    ON purchase.credit_note (business_day);
CREATE INDEX idx_credit_note_key    ON purchase.credit_note (note_key) WHERE note_key IS NOT NULL;

-- 3. Money back. Its own table, not a kind of purchase.payment: the previous version would count such a row as money paid OUT.
CREATE TABLE purchase.money_back_number_series (
    branch_id   BIGINT   NOT NULL REFERENCES core.branches(id),
    fiscal_year SMALLINT NOT NULL CHECK (fiscal_year BETWEEN 2020 AND 2100),
    last_no     INTEGER  NOT NULL CHECK (last_no BETWEEN 1 AND 999999),
    PRIMARY KEY (branch_id, fiscal_year)
);

CREATE TABLE purchase.money_back (
    id             BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    branch_id      BIGINT         NOT NULL REFERENCES core.branches(id),
    money_back_no  VARCHAR(17)    NOT NULL UNIQUE,      -- MAIN/M2627/000001: set by the guard
    save_key       UUID           NOT NULL UNIQUE,
    business_day   DATE           NOT NULL,
    supplier_id    BIGINT         NOT NULL REFERENCES core.parties(id),
    supplier_name  VARCHAR(200)   NOT NULL,
    supplier_phone VARCHAR(20),                         -- section 186 counts a person by party or phone (D18)
    mode           VARCHAR(10)    NOT NULL CHECK (mode IN ('CASH', 'UPI', 'BANK', 'CHEQUE')),
    amount         NUMERIC(14, 2) NOT NULL CHECK (amount > 0),
    reference      VARCHAR(60),
    cheque_date    DATE,
    note           VARCHAR(200),
    corrects_id    BIGINT         UNIQUE REFERENCES purchase.money_back(id), -- set: this row takes that one back
    created_at     TIMESTAMPTZ    NOT NULL,
    created_by     VARCHAR(60)    NOT NULL REFERENCES core.users(id),
    CONSTRAINT ck_money_back_reference CHECK (mode = 'CASH' OR btrim(COALESCE(reference, '')) <> ''),
    CONSTRAINT ck_money_back_note CHECK (corrects_id IS NULL OR btrim(COALESCE(note, '')) <> ''),
    CONSTRAINT ck_money_back_cheque CHECK ((mode = 'CHEQUE') = (cheque_date IS NOT NULL)),
    CONSTRAINT ck_money_back_cheque_date CHECK (cheque_date IS NULL OR corrects_id IS NOT NULL   -- as ck_supplier_payment_cheque_date
        OR (cheque_date >= business_day - INTERVAL '3 months' AND cheque_date <= business_day + INTERVAL '1 year'))
);
CREATE INDEX idx_money_back_day      ON purchase.money_back (branch_id, business_day);
CREATE INDEX idx_money_back_supplier ON purchase.money_back (supplier_id, business_day);

-- 4. The account learns two kinds.
ALTER TABLE purchase.account_entry
    ADD COLUMN return_id     BIGINT UNIQUE REFERENCES purchase.goods_return(id),
    ADD COLUMN money_back_id BIGINT UNIQUE REFERENCES purchase.money_back(id);
ALTER TABLE purchase.account_entry DROP CONSTRAINT account_entry_kind_check;
ALTER TABLE purchase.account_entry ADD CONSTRAINT account_entry_kind_check
    CHECK (kind IN ('BILL', 'BILL_CANCEL', 'PAYMENT', 'OPENING', 'RETURN', 'MONEY_BACK'));
ALTER TABLE purchase.account_entry DROP CONSTRAINT ck_purchase_account_kind;
ALTER TABLE purchase.account_entry ADD CONSTRAINT ck_purchase_account_kind CHECK (
    num_nonnulls(bill_id, payment_id, opening_id, return_id, money_back_id) = 1 AND CASE kind
        WHEN 'BILL'        THEN bill_id IS NOT NULL AND corrects_id IS NULL AND amount > 0
        WHEN 'BILL_CANCEL' THEN bill_id IS NOT NULL AND corrects_id IS NULL AND amount < 0
        WHEN 'PAYMENT'     THEN payment_id IS NOT NULL AND (corrects_id IS NULL) = (amount < 0)
        WHEN 'RETURN'      THEN return_id IS NOT NULL AND (corrects_id IS NULL) = (amount < 0)
        WHEN 'MONEY_BACK'  THEN money_back_id IS NOT NULL AND (corrects_id IS NULL) = (amount > 0)
        ELSE opening_id IS NOT NULL END);

-- 5. Append-only, for every login.
DO $$
DECLARE
    t TEXT;
BEGIN
    FOREACH t IN ARRAY ARRAY['goods_return', 'goods_return_line', 'goods_return_print', 'credit_note', 'money_back'] LOOP
        EXECUTE format('CREATE TRIGGER trg_%1$s_append_only BEFORE UPDATE OR DELETE ON purchase.%1$I
                        FOR EACH ROW EXECUTE FUNCTION purchase.append_only()', t);
        EXECUTE format('CREATE TRIGGER trg_%1$s_no_truncate BEFORE TRUNCATE ON purchase.%1$I
                        FOR EACH STATEMENT EXECUTE FUNCTION purchase.append_only()', t);
    END LOOP;
END $$;

-- 6. The formulas. LANGUAGE sql without SET or SECURITY DEFINER: PostgreSQL may put such a function's text straight into the calling query
--    (inlining), so lists stay fast. The API calls them too: what the screen suggests is what the guard works out.

-- What of a bill line has gone: every tag made from it (also sold and removed ones) and its valid untagged returns.
CREATE FUNCTION purchase.line_used(p_line BIGINT, p_without_tag BIGINT DEFAULT NULL)
RETURNS TABLE (tagged INTEGER, returned INTEGER, pieces INTEGER, gross NUMERIC, net NUMERIC, cost NUMERIC) LANGUAGE sql STABLE AS $$
    SELECT t.n, r.n, t.n + r.n, t.gross + r.gross, t.net + r.net, t.cost + r.cost
    FROM (SELECT count(*)::int AS n, COALESCE(sum(x.gross_wt), 0) AS gross, COALESCE(sum(x.net_wt), 0) AS net, COALESCE(sum(x.cost_amount), 0) AS cost
          FROM inventory.tag x WHERE x.purchase_line_id = p_line AND x.id IS DISTINCT FROM p_without_tag) t,
         (SELECT COALESCE(sum(x.pieces), 0)::int AS n, COALESCE(sum(x.gross_wt), 0) AS gross, COALESCE(sum(x.counted_net_wt), 0) AS net, COALESCE(sum(x.share_goods), 0) AS cost
          FROM purchase.valid_return_line x WHERE x.bill_line_id = p_line) r
$$;

-- The cost of p_add pieces: the line's price up to and including them, minus what was given out before; the last ones take the rest.
CREATE FUNCTION purchase.goods_share(p_amount NUMERIC, p_pieces INTEGER, p_net NUMERIC, p_used INTEGER, p_used_net NUMERIC, p_used_cost NUMERIC, p_add INTEGER, p_add_net NUMERIC)
RETURNS NUMERIC LANGUAGE sql IMMUTABLE AS $$
    SELECT CASE WHEN p_used + p_add >= p_pieces THEN GREATEST(p_amount - p_used_cost, 0)
                ELSE GREATEST(LEAST(round(p_amount * (p_used_net + p_add_net) / p_net, 2), p_amount) - p_used_cost, 0) END
$$;

-- The GST of p_add goods of a bill: see SHARES above. p_back and p_back_gst: the full shares of valid returns so far.
CREATE FUNCTION purchase.gst_share(p_gst NUMERIC, p_goods NUMERIC, p_other NUMERIC, p_back NUMERIC, p_back_gst NUMERIC, p_add NUMERIC)
RETURNS NUMERIC LANGUAGE sql IMMUTABLE AS $$
    SELECT GREATEST(round(p_gst * (p_back + p_add) / (p_goods + p_other), 2) - p_back_gst, 0)
$$;

-- The most GST for a lower agreed amount: in proportion. A hand may lower it further, never raise it.
CREATE FUNCTION purchase.gst_of_agreed(p_share_goods NUMERIC, p_share_gst NUMERIC, p_agreed NUMERIC)
RETURNS NUMERIC LANGUAGE sql IMMUTABLE AS $$
    SELECT CASE WHEN p_share_goods = 0 OR p_agreed >= p_share_goods THEN p_share_gst ELSE round(p_share_gst * p_agreed / p_share_goods, 2) END
$$;

-- PPPP/GYYYY/NNNNNN, as 132 and 134 write it out.
CREATE FUNCTION purchase.doc_no(p_prefix TEXT, p_branch BIGINT, p_letter TEXT, p_year INTEGER, p_no INTEGER)
RETURNS TEXT LANGUAGE sql IMMUTABLE AS $$
    SELECT COALESCE(p_prefix, left(p_branch::text, 4)) || '/' || p_letter || lpad((p_year % 100)::text, 2, '0') || lpad(((p_year + 1) % 100)::text, 2, '0')
           || '/' || lpad(p_no::text, 6, '0')
$$;

-- 7. A return: who, the supplier as they are now, our number. Taken back: the exact opposite, not while the supplier's note stands.
CREATE FUNCTION purchase.guard_return()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
DECLARE
    o        purchase.goods_return%ROWTYPE;
    p        core.parties%ROWTYPE;
    v_prefix TEXT;
    v_year   SMALLINT := EXTRACT(YEAR FROM NEW.business_day - INTERVAL '3 months');
    v_no     INTEGER;
BEGIN
    NEW.created_by := purchase.buyer();
    SELECT r.invoice_prefix INTO v_prefix FROM core.branches r WHERE r.id = NEW.branch_id FOR SHARE;
    IF NEW.corrects_id IS NOT NULL THEN
        SELECT * INTO o FROM purchase.goods_return x WHERE x.id = NEW.corrects_id;
        IF o.id IS NULL OR o.corrects_id IS NOT NULL OR o.branch_id <> NEW.branch_id OR o.business_day > NEW.business_day THEN
            RAISE EXCEPTION 'SUPPLIER_RETURN_INVALID' USING ERRCODE = 'CFB13',
                DETAIL = format('return %s: only this branch''s own return can be taken back, and a taking back never.', NEW.corrects_id);
        END IF;
        NEW.supplier_id := o.supplier_id;
        NEW.pieces := o.pieces;
        NEW.missing_pieces := o.missing_pieces;
        NEW.goods_amount := o.goods_amount;
        NEW.gst_amount := o.gst_amount;
        NEW.total_amount := o.total_amount;
    END IF;

    p := purchase.lock_supplier(NEW.supplier_id, NEW.branch_id);
    NEW.created_at := clock_timestamp(); -- after the wait, as 134
    NEW.supplier_name := p.name;
    NEW.supplier_gstin := NULLIF(btrim(COALESCE(p.gstin, '')), '');
    NEW.supplier_phone := NULLIF(btrim(COALESCE(p.phone, '')), '');
    NEW.supplier_address := NULLIF(concat_ws(E'\n', NULLIF(btrim(p.address), ''), NULLIF(btrim(p.city), '')), '');
    IF NEW.corrects_id IS NOT NULL THEN
        IF EXISTS (SELECT 1 FROM purchase.goods_return x WHERE x.corrects_id = NEW.corrects_id) THEN
            RAISE EXCEPTION 'SUPPLIER_ALREADY_CORRECTED' USING ERRCODE = 'CFB12', DETAIL = format('return %s was taken back before.', NEW.corrects_id);
        END IF;
        IF EXISTS (SELECT 1 FROM purchase.credit_note n WHERE n.return_id = NEW.corrects_id AND n.withdraws_id IS NULL
                     AND NOT EXISTS (SELECT 1 FROM purchase.credit_note w WHERE w.withdraws_id = n.id)) THEN
            RAISE EXCEPTION 'CREDIT_NOTE_EXISTS' USING ERRCODE = 'CFB17', DETAIL = format('return %s has a credit note.', NEW.corrects_id);
        END IF;
        -- In the order of LOCKS, before the series: pieces, then lines.
        PERFORM 1 FROM inventory.tag t WHERE t.id IN (SELECT x.tag_id FROM purchase.goods_return_line x WHERE x.return_id = NEW.corrects_id) ORDER BY t.id FOR NO KEY UPDATE;
        PERFORM 1 FROM purchase.bill_line l WHERE l.id IN (SELECT x.bill_line_id FROM purchase.goods_return_line x WHERE x.return_id = NEW.corrects_id) ORDER BY l.id FOR NO KEY UPDATE;
    END IF;

    INSERT INTO purchase.goods_return_number_series AS s (branch_id, fiscal_year, last_no) VALUES (NEW.branch_id, v_year, 1)
    ON CONFLICT (branch_id, fiscal_year) DO UPDATE SET last_no = s.last_no + 1 RETURNING s.last_no INTO v_no;
    NEW.return_no := purchase.doc_no(v_prefix, NEW.branch_id, 'G', v_year, v_no);
    RETURN NEW;
END;
$$;
CREATE TRIGGER trg_goods_return_guard BEFORE INSERT ON purchase.goods_return
    FOR EACH ROW EXECUTE FUNCTION purchase.guard_return();

-- 8. A line: only in the return's own transaction (xmin, explained in 116). Everything that is no decision of the user comes from here.
CREATE FUNCTION purchase.guard_return_line()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
DECLARE
    h      purchase.goods_return%ROWTYPE;
    t      inventory.tag%ROWTYPE;
    l      purchase.bill_line%ROWTYPE;
    b      purchase.bill%ROWTYPE;
    u      RECORD;
    v_left INTEGER;
    v_net  NUMERIC;
BEGIN
    SELECT * INTO h FROM purchase.goods_return x
    WHERE x.id = NEW.return_id AND x.corrects_id IS NULL AND x.xmin::text::bigint = pg_current_xact_id()::text::bigint % 4294967296;
    IF h.id IS NULL THEN
        RAISE EXCEPTION 'SUPPLIER_RETURN_INVALID' USING ERRCODE = 'CFB13', DETAIL = format('a line added to return %s later.', NEW.return_id);
    END IF;
    NEW.reason := NULLIF(btrim(COALESCE(NEW.reason, '')), '');

    IF NEW.kind = 'TAG' THEN
        SELECT * INTO t FROM inventory.tag x WHERE x.id = NEW.tag_id FOR NO KEY UPDATE;
        IF t.id IS NULL OR t.status <> 'IN_STOCK' OR t.branch_id <> h.branch_id OR t.supplier_id IS DISTINCT FROM h.supplier_id THEN
            RAISE EXCEPTION 'SUPPLIER_RETURN_INVALID' USING ERRCODE = 'CFB13',
                DETAIL = format('piece %s is not in stock here, or not from this supplier.', NEW.tag_id);
        END IF;
        SELECT * INTO l FROM purchase.bill_line x WHERE x.id = t.purchase_line_id; -- not locked: a tag never changes its line
        NEW.bill_line_id := NULL;
        NEW.pieces := 1;
        NEW.stone_wt := t.stone_wt;
        NEW.expected_gross_wt := t.gross_wt;
        NEW.counted_net_wt := t.net_wt;
        NEW.share_goods := CASE WHEN l.id IS NOT NULL THEN COALESCE(t.cost_amount, 0) END;
        NEW.tag_no := t.tag_no;
        NEW.huids := (SELECT left(string_agg(x.huid, ', ' ORDER BY x.id), 200) FROM inventory.tag_huid x WHERE x.tag_id = t.id);
    ELSE
        SELECT * INTO l FROM purchase.bill_line x WHERE x.id = NEW.bill_line_id FOR NO KEY UPDATE;
        IF l.id IS NULL OR EXISTS (SELECT 1 FROM purchase.bill_cancel c WHERE c.bill_id = l.bill_id) THEN
            RAISE EXCEPTION 'SUPPLIER_RETURN_INVALID' USING ERRCODE = 'CFB13', DETAIL = format('bill line %s: no such line, or its bill is cancelled.', NEW.bill_line_id);
        END IF;
        SELECT * INTO u FROM purchase.line_used(l.id);
        v_left := l.pieces - u.pieces;
        v_net := GREATEST(l.net_wt - u.net, 0);
        IF NEW.kind = 'MISSING' THEN
            -- Nothing to weigh. All that is left: the bill's weight for it. Some of it: as typed from the bill.
            IF NEW.pieces = v_left THEN
                NEW.stone_wt := GREATEST(l.gross_wt - u.gross - v_net, 0);
                NEW.gross_wt := v_net + NEW.stone_wt;
            END IF;
            NEW.expected_gross_wt := NULL;
        ELSE
            NEW.expected_gross_wt := CASE WHEN NEW.pieces = v_left THEN l.gross_wt - u.gross END;
        END IF;
        NEW.stone_wt := COALESCE(NEW.stone_wt, 0);
        IF NEW.pieces > v_left OR v_net = 0 OR (NEW.pieces < v_left AND NEW.gross_wt - NEW.stone_wt > v_net + 0.010 * NEW.pieces) THEN
            RAISE EXCEPTION 'SUPPLIER_RETURN_NO_PIECES' USING ERRCODE = 'CFB14',
                DETAIL = format('line %s has %s pieces and %s g left.', l.id, v_left, v_net);
        END IF;
        NEW.counted_net_wt := CASE WHEN NEW.pieces = v_left THEN v_net ELSE LEAST(NEW.gross_wt - NEW.stone_wt, v_net) END;
        NEW.share_goods := purchase.goods_share(l.amount, l.pieces, l.net_wt, u.pieces, u.net, u.cost, NEW.pieces, NEW.counted_net_wt);
        NEW.tag_id := NULL;
        NEW.tag_no := NULL;
        NEW.huids := NULL;
    END IF;
    NEW.net_wt := NEW.gross_wt - NEW.stone_wt;
    SELECT c.name INTO NEW.category_name FROM inventory.item_category c WHERE c.id = COALESCE(t.category_id, l.category_id);
    SELECT m.code INTO NEW.purity_code FROM core.metal_purities m WHERE m.id = COALESCE(t.purity_id, l.purity_id);

    IF l.id IS NULL THEN -- a piece without a bill: both amounts are typed
        NEW.bill_id := NULL;
        NEW.share_gst := NULL;
        IF NEW.gst_amount > NEW.goods_amount OR (NEW.gst_amount > 0 AND h.supplier_gstin IS NULL) THEN
            RAISE EXCEPTION 'SUPPLIER_RETURN_INVALID' USING ERRCODE = 'CFB13', DETAIL = format('GST %s on goods of %s.', NEW.gst_amount, NEW.goods_amount);
        END IF;
    ELSE
        SELECT * INTO b FROM purchase.bill x WHERE x.id = l.bill_id;
        IF b.branch_id <> h.branch_id OR b.supplier_id <> h.supplier_id THEN
            RAISE EXCEPTION 'SUPPLIER_RETURN_INVALID' USING ERRCODE = 'CFB13', DETAIL = format('bill %s is of another branch or supplier.', b.bill_no);
        END IF;
        NEW.bill_id := b.id;
        -- Under the supplier's lock: nobody else returns goods of this bill now. Earlier lines of this return are seen too.
        SELECT purchase.gst_share(b.gst_amount, b.goods_amount, b.other_amount, COALESCE(sum(x.share_goods), 0), COALESCE(sum(x.share_gst), 0), NEW.share_goods)
        INTO NEW.share_gst FROM purchase.valid_return_line x WHERE x.bill_id = b.id;
        IF NEW.goods_amount > NEW.share_goods OR NEW.gst_amount > purchase.gst_of_agreed(NEW.share_goods, NEW.share_gst, NEW.goods_amount)
           OR (NEW.reason IS NULL AND (NEW.goods_amount, NEW.gst_amount) IS DISTINCT FROM (NEW.share_goods, NEW.share_gst)) THEN
            RAISE EXCEPTION 'SUPPLIER_SHARE_CHANGED' USING ERRCODE = 'CFB15',
                DETAIL = format('line %s: the share is %s and GST %s.', NEW.line_no, NEW.share_goods, NEW.share_gst);
        END IF;
    END IF;
    IF NEW.reason IS NULL AND (NEW.kind = 'MISSING' OR abs(NEW.gross_wt - NEW.expected_gross_wt) > 0.010 * NEW.pieces) THEN
        RAISE EXCEPTION 'SUPPLIER_RETURN_REASON' USING ERRCODE = 'CFB16', DETAIL = format('line %s.', NEW.line_no);
    END IF;
    RETURN NEW;
END;
$$;
CREATE TRIGGER trg_goods_return_line_guard BEFORE INSERT ON purchase.goods_return_line
    FOR EACH ROW EXECUTE FUNCTION purchase.guard_return_line();

-- 9. The piece leaves the stock with its line. The tag was locked by the guard, so its movement ids are in commit order (D20).
CREATE FUNCTION purchase.move_returned_tag(p_tag BIGINT, p_return BIGINT, p_back BOOLEAN)
RETURNS VOID LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $$
BEGIN
    UPDATE inventory.tag SET status = CASE WHEN p_back THEN 'IN_STOCK' ELSE 'SENT_BACK' END WHERE id = p_tag;
    INSERT INTO inventory.stock_movement (tag_id, movement_type, from_branch_id, to_branch_id, gross_wt, net_wt, fine_wt, ref_doc_type, ref_doc_id)
    SELECT t.id, CASE WHEN p_back THEN 'BACK_VOID' ELSE 'SENT_BACK' END, CASE WHEN NOT p_back THEN t.branch_id END, CASE WHEN p_back THEN t.branch_id END,
           t.gross_wt, t.net_wt, t.fine_wt, 'purchase.goods_return', p_return
    FROM inventory.tag t WHERE t.id = p_tag;
END;
$$;

CREATE FUNCTION purchase.write_return_line()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
BEGIN
    PERFORM purchase.move_returned_tag(NEW.tag_id, NEW.return_id, FALSE);
    RETURN NULL;
END;
$$;
CREATE TRIGGER trg_goods_return_line_moves AFTER INSERT ON purchase.goods_return_line
    FOR EACH ROW WHEN (NEW.tag_id IS NOT NULL) EXECUTE FUNCTION purchase.write_return_line();

-- The account row belongs to the return; a taking back also puts the pieces in stock again.
CREATE FUNCTION purchase.write_return_entry()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
DECLARE
    v_tag BIGINT;
BEGIN
    INSERT INTO purchase.account_entry (supplier_id, branch_id, business_day, kind, amount, return_id, corrects_id, created_at, created_by)
    VALUES (NEW.supplier_id, NEW.branch_id, NEW.business_day, 'RETURN', CASE WHEN NEW.corrects_id IS NULL THEN -NEW.total_amount ELSE NEW.total_amount END,
            NEW.id, (SELECT e.id FROM purchase.account_entry e WHERE e.return_id = NEW.corrects_id), NEW.created_at, NEW.created_by);
    FOR v_tag IN SELECT x.tag_id FROM purchase.goods_return_line x WHERE x.return_id = NEW.corrects_id AND x.tag_id IS NOT NULL ORDER BY x.tag_id LOOP
        PERFORM purchase.move_returned_tag(v_tag, NEW.id, TRUE);
    END LOOP;
    RETURN NULL;
END;
$$;
CREATE TRIGGER trg_goods_return_entry AFTER INSERT ON purchase.goods_return
    FOR EACH ROW EXECUTE FUNCTION purchase.write_return_entry();

-- At COMMIT: the lines are there and add up.
CREATE FUNCTION purchase.check_return()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
BEGIN
    IF NOT EXISTS ( -- also true without any line: sum() of nothing is NULL
        SELECT 1 FROM purchase.goods_return_line x WHERE x.return_id = NEW.id
        HAVING sum(x.goods_amount) = NEW.goods_amount AND sum(x.gst_amount) = NEW.gst_amount
           AND COALESCE(sum(x.pieces) FILTER (WHERE x.kind <> 'MISSING'), 0) = NEW.pieces
           AND COALESCE(sum(x.pieces) FILTER (WHERE x.kind = 'MISSING'), 0) = NEW.missing_pieces) THEN
        RAISE EXCEPTION 'SUPPLIER_RETURN_INVALID' USING ERRCODE = 'CFB13', DETAIL = format('return %s: the lines do not add up.', NEW.return_no);
    END IF;
    RETURN NULL;
END;
$$;
CREATE CONSTRAINT TRIGGER trg_goods_return_check AFTER INSERT ON purchase.goods_return
    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW WHEN (NEW.corrects_id IS NULL) EXECUTE FUNCTION purchase.check_return();

CREATE FUNCTION purchase.number_return_print()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
BEGIN
    NEW.printed_by := purchase.buyer();
    PERFORM 1 FROM core.parties p WHERE p.id = (SELECT x.supplier_id FROM purchase.goods_return x WHERE x.id = NEW.return_id) FOR NO KEY UPDATE;
    NEW.printed_at := clock_timestamp();
    SELECT COALESCE(max(x.copy_no), 0) + 1 INTO NEW.copy_no FROM purchase.goods_return_print x WHERE x.return_id = NEW.return_id;
    RETURN NEW;
END;
$$;
CREATE TRIGGER trg_goods_return_print_number BEFORE INSERT ON purchase.goods_return_print
    FOR EACH ROW EXECUTE FUNCTION purchase.number_return_print();

-- 10. The supplier's note, under the supplier's lock. It changes no balance, so an inactive supplier's may still be entered.
CREATE FUNCTION purchase.guard_credit_note()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
DECLARE
    h purchase.goods_return%ROWTYPE;
    o purchase.credit_note%ROWTYPE;
BEGIN
    NEW.created_by := purchase.buyer();
    IF NEW.withdraws_id IS NOT NULL THEN
        SELECT * INTO o FROM purchase.credit_note n WHERE n.id = NEW.withdraws_id;
        IF o.id IS NULL OR o.withdraws_id IS NOT NULL THEN
            RAISE EXCEPTION 'SUPPLIER_RETURN_INVALID' USING ERRCODE = 'CFB13', DETAIL = format('note %s can not be withdrawn.', NEW.withdraws_id);
        END IF;
        NEW.return_id := o.return_id;
        NEW.note_no := o.note_no;
        NEW.note_date := o.note_date;
        NEW.taxable_amount := o.taxable_amount;
        NEW.gst_amount := o.gst_amount;
    END IF;
    SELECT * INTO h FROM purchase.goods_return x WHERE x.id = NEW.return_id;
    PERFORM 1 FROM core.parties p WHERE p.id = h.supplier_id FOR NO KEY UPDATE;
    NEW.created_at := clock_timestamp();
    NEW.is_confirmation := h.supplier_gstin IS NULL AND h.gst_amount = 0;
    NEW.note_no := NULLIF(btrim(COALESCE(NEW.note_no, '')), '');
    NEW.note_key := COALESCE(NULLIF(regexp_replace(upper(NEW.note_no), '[^[:alnum:]]', '', 'g'), ''), NEW.note_no);
    IF NEW.withdraws_id IS NOT NULL THEN
        IF EXISTS (SELECT 1 FROM purchase.credit_note w WHERE w.withdraws_id = NEW.withdraws_id) THEN
            RAISE EXCEPTION 'SUPPLIER_ALREADY_CORRECTED' USING ERRCODE = 'CFB12', DETAIL = format('note %s was withdrawn before.', NEW.withdraws_id);
        END IF;
        RETURN NEW;
    END IF;
    IF h.corrects_id IS NOT NULL OR EXISTS (SELECT 1 FROM purchase.goods_return c WHERE c.corrects_id = h.id) THEN
        RAISE EXCEPTION 'SUPPLIER_RETURN_INVALID' USING ERRCODE = 'CFB13', DETAIL = format('return %s was taken back.', h.return_no);
    END IF;
    IF EXISTS (SELECT 1 FROM purchase.credit_note n WHERE n.return_id = h.id AND n.withdraws_id IS NULL
                 AND NOT EXISTS (SELECT 1 FROM purchase.credit_note w WHERE w.withdraws_id = n.id)) THEN
        RAISE EXCEPTION 'CREDIT_NOTE_EXISTS' USING ERRCODE = 'CFB17', DETAIL = format('return %s has a credit note.', h.return_no);
    END IF;
    RETURN NEW;
END;
$$;
CREATE TRIGGER trg_credit_note_guard BEFORE INSERT ON purchase.credit_note
    FOR EACH ROW EXECUTE FUNCTION purchase.guard_credit_note();

-- 11. Money back: never more than the advance, over all branches, under the supplier's lock.
CREATE FUNCTION purchase.guard_money_back()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
DECLARE
    o         purchase.money_back%ROWTYPE;
    p         core.parties%ROWTYPE;
    v_prefix  TEXT;
    v_year    SMALLINT := EXTRACT(YEAR FROM NEW.business_day - INTERVAL '3 months');
    v_no      INTEGER;
    v_balance NUMERIC;
BEGIN
    NEW.created_by := purchase.buyer();
    SELECT r.invoice_prefix INTO v_prefix FROM core.branches r WHERE r.id = NEW.branch_id FOR SHARE; -- a count sees it whole or not at all
    IF NEW.corrects_id IS NOT NULL THEN
        SELECT * INTO o FROM purchase.money_back x WHERE x.id = NEW.corrects_id;
        IF o.id IS NULL OR o.corrects_id IS NOT NULL OR o.branch_id <> NEW.branch_id OR o.business_day > NEW.business_day THEN
            RAISE EXCEPTION 'SUPPLIER_PAYMENT_INVALID' USING ERRCODE = 'CFB09', DETAIL = format('money back %s can not be taken back here.', NEW.corrects_id);
        END IF;
        NEW.supplier_id := o.supplier_id;
        NEW.mode := o.mode;
        NEW.amount := o.amount;
        NEW.reference := o.reference;
        NEW.cheque_date := o.cheque_date;
    END IF;
    p := purchase.lock_supplier(NEW.supplier_id, NEW.branch_id);
    NEW.created_at := clock_timestamp();
    NEW.supplier_name := p.name;
    NEW.supplier_phone := NULLIF(btrim(COALESCE(p.phone, '')), '');
    IF NEW.corrects_id IS NOT NULL THEN
        IF EXISTS (SELECT 1 FROM purchase.money_back x WHERE x.corrects_id = NEW.corrects_id) THEN
            RAISE EXCEPTION 'SUPPLIER_ALREADY_CORRECTED' USING ERRCODE = 'CFB12', DETAIL = format('money back %s was taken back before.', NEW.corrects_id);
        END IF;
    ELSE
        SELECT COALESCE(sum(e.amount), 0) INTO v_balance FROM purchase.account_entry e WHERE e.supplier_id = NEW.supplier_id;
        IF NEW.amount > -v_balance THEN
            RAISE EXCEPTION 'MONEY_BACK_TOO_MUCH' USING ERRCODE = 'CFB18', DETAIL = format('the balance is %s.', v_balance);
        END IF;
    END IF;
    INSERT INTO purchase.money_back_number_series AS s (branch_id, fiscal_year, last_no) VALUES (NEW.branch_id, v_year, 1)
    ON CONFLICT (branch_id, fiscal_year) DO UPDATE SET last_no = s.last_no + 1 RETURNING s.last_no INTO v_no;
    NEW.money_back_no := purchase.doc_no(v_prefix, NEW.branch_id, 'M', v_year, v_no);
    RETURN NEW;
END;
$$;
CREATE TRIGGER trg_money_back_guard BEFORE INSERT ON purchase.money_back
    FOR EACH ROW EXECUTE FUNCTION purchase.guard_money_back();

CREATE FUNCTION purchase.write_money_back_entry()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
BEGIN
    INSERT INTO purchase.account_entry (supplier_id, branch_id, business_day, kind, amount, money_back_id, corrects_id, created_at, created_by)
    VALUES (NEW.supplier_id, NEW.branch_id, NEW.business_day, 'MONEY_BACK', CASE WHEN NEW.corrects_id IS NULL THEN NEW.amount ELSE -NEW.amount END,
            NEW.id, (SELECT e.id FROM purchase.account_entry e WHERE e.money_back_id = NEW.corrects_id), NEW.created_at, NEW.created_by);
    RETURN NULL;
END;
$$;
CREATE TRIGGER trg_money_back_entry AFTER INSERT ON purchase.money_back
    FOR EACH ROW EXECUTE FUNCTION purchase.write_money_back_entry();

-- 12. A payment may name a third kind of debt: money the supplier gave back for goods that are in stock again (134 with MONEY_BACK).
CREATE OR REPLACE FUNCTION purchase.guard_payment_bill()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM purchase.payment p JOIN purchase.account_entry e ON e.id = NEW.entry_id AND e.supplier_id = p.supplier_id
        WHERE p.id = NEW.payment_id AND p.corrects_id IS NULL AND p.xmin::text::bigint = pg_current_xact_id()::text::bigint % 4294967296
          AND e.kind IN ('BILL', 'OPENING', 'MONEY_BACK') AND e.amount > 0 AND e.corrects_id IS NULL AND NEW.amount <= e.amount
          AND NOT EXISTS (SELECT 1 FROM purchase.account_entry c WHERE c.corrects_id = e.id OR (c.kind = 'BILL_CANCEL' AND c.bill_id = e.bill_id))) THEN
        RAISE EXCEPTION 'SUPPLIER_PAYMENT_INVALID' USING ERRCODE = 'CFB09',
            DETAIL = format('payment %s can not be given for account row %s.', NEW.payment_id, NEW.entry_id);
    END IF;
    RETURN NEW;
END;
$$;

-- 13. Tagging, closing and cancelling count what went back (132, 134).
CREATE OR REPLACE FUNCTION purchase.guard_tag()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
DECLARE
    l purchase.bill_line%ROWTYPE;
    b purchase.bill%ROWTYPE;
    u RECORD;
BEGIN
    IF TG_OP = 'UPDATE' AND (NEW.purchase_line_id IS DISTINCT FROM OLD.purchase_line_id OR NEW.category_id <> OLD.category_id
                             OR NEW.purity_id <> OLD.purity_id OR NEW.supplier_id IS DISTINCT FROM OLD.supplier_id) THEN
        RAISE EXCEPTION 'PURCHASE_TAG_MISMATCH' USING ERRCODE = 'CFB07', DETAIL = format('tag %s: bill, category, purity and supplier stay.', OLD.tag_no);
    END IF;

    -- Everybody who tags from this line, corrects such a weight or sends untagged pieces back queues here. NO KEY: see LOCKS.
    SELECT * INTO l FROM purchase.bill_line WHERE id = NEW.purchase_line_id FOR NO KEY UPDATE;
    IF l.id IS NULL THEN RETURN NEW; END IF; -- the foreign key refuses it
    SELECT * INTO u FROM purchase.line_used(l.id, NEW.id);

    IF TG_OP = 'INSERT' THEN
        SELECT * INTO b FROM purchase.bill WHERE id = l.bill_id;
        IF b.branch_id <> NEW.branch_id OR l.category_id <> NEW.category_id OR l.purity_id <> NEW.purity_id THEN
            RAISE EXCEPTION 'PURCHASE_TAG_MISMATCH' USING ERRCODE = 'CFB07', DETAIL = format('the tag differs from line %s of %s.', l.line_no, b.bill_no);
        END IF;
        IF EXISTS (SELECT 1 FROM purchase.bill_cancel c WHERE c.bill_id = b.id) OR EXISTS (SELECT 1 FROM purchase.line_close c WHERE c.line_id = l.id) THEN
            RAISE EXCEPTION 'PURCHASE_LINE_CLOSED' USING ERRCODE = 'CFB05', DETAIL = format('line %s of %s is closed.', l.line_no, b.bill_no);
        END IF;
        NEW.supplier_id := b.supplier_id;
        NEW.cost_amount := purchase.goods_share(l.amount, l.pieces, l.net_wt, u.pieces, u.net, u.cost, 1, NEW.net_wt);
    ELSE
        -- A corrected weight gets its cost worked out again: else 25 g typed for 5 g would keep five times the cost for good.
        NEW.cost_amount := CASE WHEN u.pieces + 1 >= l.pieces THEN GREATEST(l.amount - u.cost, 0)
                                ELSE GREATEST(LEAST(round(l.amount * NEW.net_wt / l.net_wt, 2), l.amount - u.cost), 0) END;
    END IF;

    IF u.pieces + 1 > l.pieces OR u.net + NEW.net_wt > l.net_wt + 0.010 * l.pieces THEN
        RAISE EXCEPTION 'PURCHASE_LINE_FULL' USING ERRCODE = 'CFB04',
            DETAIL = format('line %s: %s of %s pieces and %s of %s g are tagged or went back.', l.line_no, u.pieces, l.pieces, u.net, l.net_wt);
    END IF;
    RETURN NEW;
END;
$$;

CREATE OR REPLACE FUNCTION purchase.guard_close()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
DECLARE
    l purchase.bill_line%ROWTYPE;
    u RECORD;
BEGIN
    NEW.closed_by := purchase.buyer();
    NEW.closed_at := clock_timestamp();
    SELECT * INTO l FROM purchase.bill_line WHERE id = NEW.line_id FOR NO KEY UPDATE;
    IF l.id IS NULL THEN RETURN NEW; END IF; -- the foreign key refuses it
    SELECT * INTO u FROM purchase.line_used(l.id);
    IF u.pieces >= l.pieces OR EXISTS (SELECT 1 FROM purchase.line_close c WHERE c.line_id = l.id)
       OR EXISTS (SELECT 1 FROM purchase.bill_cancel c WHERE c.bill_id = l.bill_id) THEN
        RAISE EXCEPTION 'PURCHASE_LINE_CLOSED' USING ERRCODE = 'CFB05', DETAIL = format('line %s has nothing left to close.', l.line_no);
    END IF;
    NEW.left_pieces := l.pieces - u.pieces;
    NEW.left_net_wt := l.net_wt - u.net;
    RETURN NEW;
END;
$$;

CREATE OR REPLACE FUNCTION purchase.guard_cancel()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
DECLARE
    b purchase.bill%ROWTYPE;
BEGIN
    NEW.cancelled_by := purchase.buyer();
    SELECT * INTO b FROM purchase.bill WHERE id = NEW.bill_id;
    PERFORM 1 FROM core.parties p WHERE p.id = b.supplier_id FOR NO KEY UPDATE; -- the supplier first now, see LOCKS
    PERFORM 1 FROM purchase.bill_line l WHERE l.bill_id = NEW.bill_id ORDER BY l.id FOR NO KEY UPDATE;
    NEW.cancelled_at := clock_timestamp();
    -- CFB06 for both: the previous version knows it, and says "pieces were tagged".
    IF EXISTS (SELECT 1 FROM inventory.tag t JOIN purchase.bill_line l ON l.id = t.purchase_line_id WHERE l.bill_id = NEW.bill_id)
       OR EXISTS (SELECT 1 FROM purchase.valid_return_line x WHERE x.bill_id = NEW.bill_id) THEN
        RAISE EXCEPTION 'PURCHASE_HAS_TAGS' USING ERRCODE = 'CFB06', DETAIL = format('pieces of bill %s are tagged or went back.', NEW.bill_id);
    END IF;
    IF b.id IS NULL OR EXISTS (SELECT 1 FROM purchase.bill_cancel c WHERE c.bill_id = NEW.bill_id) THEN RETURN NEW; END IF; -- the keys refuse it
    IF NOT EXISTS (SELECT 1 FROM core.parties p WHERE p.id = b.supplier_id AND p.is_active AND p.is_supplier) THEN
        RAISE EXCEPTION 'PURCHASE_BILL_INVALID' USING ERRCODE = 'CFB03', DETAIL = format('supplier %s of bill %s is not active.', b.supplier_id, b.bill_no);
    END IF;
    INSERT INTO purchase.account_entry (supplier_id, branch_id, business_day, kind, amount, bill_id, created_at, created_by)
    VALUES (b.supplier_id, b.branch_id, NEW.business_day, 'BILL_CANCEL', -b.total_amount, b.id, NEW.cancelled_at, NEW.cancelled_by);
    RETURN NEW;
END;
$$;

-- 14. Stock (D16, D20): a new status, two new movements, and the words a stock count stores. The wider CHECKs of the count also let the
--     PREVIOUS version close a count in which a returned piece was scanned.
ALTER TABLE inventory.tag DROP CONSTRAINT tag_status_check;
ALTER TABLE inventory.tag ADD CONSTRAINT tag_status_check CHECK (status IN ('IN_STOCK', 'SOLD', 'REMOVED', 'SENT_BACK'));
ALTER TABLE inventory.stock_movement DROP CONSTRAINT ck_stock_movement_type;
ALTER TABLE inventory.stock_movement ADD CONSTRAINT ck_stock_movement_type
    CHECK (movement_type IN ('ENTRY', 'ADJUST', 'TRANSFER', 'REMOVE', 'SALE', 'SALE_VOID', 'SENT_BACK', 'BACK_VOID'));
ALTER TABLE inventory.stock_movement ADD CONSTRAINT ck_stock_movement_sent_back
    CHECK (movement_type NOT IN ('SENT_BACK', 'BACK_VOID') OR (ref_doc_type IS NOT NULL AND ref_doc_id IS NOT NULL));
ALTER TABLE inventory.stock_count_scan DROP CONSTRAINT stock_count_scan_answer_check;
ALTER TABLE inventory.stock_count_scan ADD CONSTRAINT stock_count_scan_answer_check
    CHECK (answer IN ('FOUND', 'SOLD', 'REMOVED', 'SENT_BACK', 'OTHER_BRANCH', 'OTHER_CATEGORY', 'UNKNOWN'));
ALTER TABLE inventory.stock_count_piece DROP CONSTRAINT stock_count_piece_why_check;
ALTER TABLE inventory.stock_count_piece ADD CONSTRAINT stock_count_piece_why_check CHECK (why IN (
    'ENTRY', 'MOVED_IN', 'SALE_VOID', 'BACK_VOID', 'CATEGORY',        -- TO_CHECK
    'SOLD', 'REMOVED', 'SENT_BACK', 'MOVED_OUT',                      -- LEFT (all but MOVED_OUT also UNEXPECTED)
    'OTHER_BRANCH', 'OTHER_CATEGORY', 'UNKNOWN'));                    -- UNEXPECTED

-- The guard of 116 with the new status: out only with a return that names the piece, in again only when that return was taken back.
CREATE OR REPLACE FUNCTION inventory.guard_tag()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
DECLARE
    v_status_only TEXT[] := ARRAY['status', 'updated_at', 'updated_by', 'row_version'];
    v_only_status BOOLEAN;
BEGIN
    IF TG_OP = 'DELETE' THEN
        RAISE EXCEPTION 'TAG_NOT_EDITABLE' USING ERRCODE = 'CFS01',
            DETAIL = format('tag %s cannot be deleted.', OLD.tag_no);
    END IF;
    IF NEW.status IS DISTINCT FROM OLD.status THEN
        v_only_status := (to_jsonb(OLD) - v_status_only) = (to_jsonb(NEW) - v_status_only);
        IF OLD.status = 'SOLD' AND NEW.status = 'IN_STOCK' AND v_only_status
           AND EXISTS (
                SELECT 1 FROM sales.invoice i
                WHERE i.status = 'VOID'
                  AND i.id = (SELECT m.ref_doc_id FROM inventory.stock_movement m
                              WHERE m.tag_id = OLD.id AND m.movement_type = 'SALE' AND m.ref_doc_type = 'sales.invoice'
                              ORDER BY m.id DESC LIMIT 1)) THEN
            RETURN NEW;
        END IF;
        IF OLD.status = 'SENT_BACK' AND NEW.status = 'IN_STOCK' AND v_only_status
           AND NOT EXISTS (SELECT 1 FROM purchase.valid_return_line x WHERE x.tag_id = OLD.id) THEN
            RETURN NEW;
        END IF;
        IF NEW.status = 'SENT_BACK' AND NOT (OLD.status = 'IN_STOCK' AND v_only_status
           AND EXISTS (SELECT 1 FROM purchase.valid_return_line x WHERE x.tag_id = OLD.id)) THEN
            RAISE EXCEPTION 'TAG_NOT_EDITABLE' USING ERRCODE = 'CFS01',
                DETAIL = format('tag %s goes back to its supplier only with a return.', OLD.tag_no);
        END IF;
    END IF;
    IF OLD.status <> 'IN_STOCK' THEN
        RAISE EXCEPTION 'TAG_NOT_EDITABLE' USING ERRCODE = 'CFS01',
            DETAIL = format('tag %s is %s and cannot change.', OLD.tag_no, OLD.status);
    END IF;
    IF NEW.tag_no IS DISTINCT FROM OLD.tag_no THEN
        RAISE EXCEPTION 'TAG_NOT_EDITABLE' USING ERRCODE = 'CFS01',
            DETAIL = format('tag %s: the tag number never changes.', OLD.tag_no);
    END IF;
    RETURN NEW;
END;
$$;

-- 15. Day close (D21): cash back from a supplier is in suppliers_in, its correction in suppliers_out; only what was seen is counted apart.
ALTER TABLE cash.count ADD COLUMN money_back_seen INTEGER NOT NULL DEFAULT 0 CHECK (money_back_seen >= 0);

-- 16. The evening summary (D23) tells each of the three once.
ALTER TABLE summary.day_item DROP CONSTRAINT ck_day_item_kind;
ALTER TABLE summary.day_item ADD CONSTRAINT ck_day_item_kind
    CHECK (kind IN ('BILL', 'VOID', 'CLOSING', 'COUNT', 'ESTIMATE', 'RECEIPT', 'OPENING', 'WEIGHING', 'SENT_OUT', 'GOLD_BACK', 'GOLD_USED',
                    'PURCHASE', 'PURCHASE_CANCEL', 'LINE_CLOSED', 'SUPPLIER_PAYMENT', 'SUPPLIER_OPENING',
                    'SUPPLIER_RETURN', 'CREDIT_NOTE', 'SUPPLIER_MONEY_BACK'));

-- 17. D17: the app adds rows and reads the view; numbers come only from the triggers. AppRoleCheck lists the same. It may run the four
--     formulas, which only calculate and read.
REVOKE INSERT, UPDATE, DELETE ON purchase.goods_return_number_series, purchase.money_back_number_series, purchase.valid_return_line FROM caratflow_app;
REVOKE UPDATE, DELETE ON purchase.goods_return, purchase.goods_return_line, purchase.goods_return_print, purchase.credit_note, purchase.money_back FROM caratflow_app;
REVOKE EXECUTE ON ALL ROUTINES IN SCHEMA purchase FROM PUBLIC;
GRANT EXECUTE ON FUNCTION purchase.line_used, purchase.goods_share, purchase.gst_share, purchase.gst_of_agreed TO caratflow_app;

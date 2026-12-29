-- ============================================================================
-- Purchases (D27), step 2: what the shop pays its suppliers.
--
--     purchase.payment         money given to a supplier, with our own number PPPP/VYYYY/NNNNNN (V = voucher). It counts as paid when
--                              it is given, a post-dated cheque too. A mistake, or a cheque that bounced, is taken back by one exact
--                              opposite payment that names the first (corrects_id), never by an edit.
--     purchase.payment_bill    which debts it was given for. It names the ACCOUNT ROW of the debt, not the bill, as 124 does and for
--                              the same reason: one kind of target for bills and opening balances, and a payment never locks a bill
--                              (a cancel locks the bill's lines first and the supplier second; a payment the other way round could
--                              wait for it for ever). What is not named is "on account" and pays the oldest due first.
--     purchase.payment_print   each time a voucher's print was opened, as ledger.receipt_print (129)
--     purchase.opening         what the shop owed a supplier before CaratFlow (+), or an advance it had given (-); once per supplier
--
-- No "paid" flag is stored anywhere: AccountSettler works out from the rows what is still due.
--
-- WHO WRITES WHAT (D17, as in 132): caratflow_app adds payments, their parts, prints and openings. Numbers, the supplier as they were,
-- the cash total of the day, copy numbers and the account rows are written by the SECURITY DEFINER triggers here. The app login keeps
-- SELECT only on purchase.account_entry and on the number series.
--
-- Errors (class 'CF', mapped by PostgresErrorMap); CFB01 to CFB08 are in 132:
--     CFB02 PURCHASE_ROLE_NOT_ALLOWED    403  payments: OWNER, ADMIN, MANAGER; openings: OWNER, ADMIN
--     CFB09 SUPPLIER_PAYMENT_INVALID     409  no supplier of this branch, a correction that fits no payment, a part that is no debt
--     CFB10 SUPPLIER_OPENING_EXISTS      409  the supplier has a valid opening balance
--     CFB11 SUPPLIER_INACTIVE            409  the supplier is not active: make them active first, then their account can change
--     CFB12 SUPPLIER_ALREADY_CORRECTED   409  the payment or opening balance was taken back before
--
-- LOCKS (D27). Payment, correction: branch FOR SHARE, SUPPLIER, V series. Opening, print, deactivating: SUPPLIER. Bill: SUPPLIER, P series.
-- Cancel: the bill's lines, SUPPLIER. New tag: the line, tag series. Count and closing: the branch only. Nobody who holds a supplier
-- waits for a branch or a line, so nobody waits in a circle. The branch lock is what makes a count see a payment whole or not at all.
--
-- Backward compatible (AGENTS.md): new tables, nullable columns, columns with a default, wider CHECKs. A RUNNING previous version goes
-- on working: it shows an account without payments, and its day close does not know them (D27 says what it shows then). It can't be
-- STARTED again on this schema: its AppRoleCheck expects full rights on every table it doesn't know. From this version on that check
-- lets a newer schema pass (D17).
-- ============================================================================

-- 1. Payments.
CREATE TABLE purchase.payment_number_series (
    branch_id   BIGINT   NOT NULL REFERENCES core.branches(id),
    fiscal_year SMALLINT NOT NULL CHECK (fiscal_year BETWEEN 2020 AND 2100),
    last_no     INTEGER  NOT NULL CHECK (last_no BETWEEN 1 AND 999999),
    PRIMARY KEY (branch_id, fiscal_year)
);

CREATE TABLE purchase.payment (
    id                BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    branch_id         BIGINT         NOT NULL REFERENCES core.branches(id),
    payment_no        VARCHAR(17)    NOT NULL UNIQUE,   -- MAIN/V2627/000001: set by the guard
    save_key          UUID           NOT NULL UNIQUE,   -- made by the browser: a repeat after a lost answer
    business_day      DATE           NOT NULL,          -- the Indian day, from the API's clock
    supplier_id       BIGINT         NOT NULL REFERENCES core.parties(id),
    supplier_name     VARCHAR(200)   NOT NULL,          -- as they were: a later edit of the party changes no voucher
    supplier_gstin    VARCHAR(15),
    supplier_phone    VARCHAR(20),
    mode              VARCHAR(10)    NOT NULL CHECK (mode IN ('CASH', 'UPI', 'BANK', 'CHEQUE')),
    amount            NUMERIC(14, 2) NOT NULL CHECK (amount > 0),
    reference         VARCHAR(60),
    cheque_date       DATE,                             -- the date written on the cheque
    note              VARCHAR(200),
    corrects_id       BIGINT         UNIQUE REFERENCES purchase.payment(id), -- set: this row takes that payment back
    -- CASH: what this supplier got in cash that day in all branches, this payment included, without payments taken back by then.
    cash_day_total    NUMERIC(14, 2),
    -- The shop as it was, for the voucher.
    seller_name       VARCHAR(200),
    seller_legal_name VARCHAR(200),
    seller_address    TEXT,
    seller_phone      VARCHAR(20),
    seller_gstin      VARCHAR(15),
    created_at        TIMESTAMPTZ    NOT NULL,
    created_by        VARCHAR(60)    NOT NULL REFERENCES core.users(id),
    CONSTRAINT ck_supplier_payment_reference CHECK (mode = 'CASH' OR btrim(COALESCE(reference, '')) <> ''),
    CONSTRAINT ck_supplier_payment_note CHECK (corrects_id IS NULL OR btrim(COALESCE(note, '')) <> ''),
    CONSTRAINT ck_supplier_payment_cheque CHECK ((mode = 'CHEQUE') = (cheque_date IS NOT NULL)),
    -- A bank takes a cheque for three months from its date; more than a year ahead is a slip of the finger. A correction repeats the
    -- first payment's date, however long ago that was.
    CONSTRAINT ck_supplier_payment_cheque_date CHECK (cheque_date IS NULL OR corrects_id IS NOT NULL
        OR (cheque_date >= business_day - INTERVAL '3 months' AND cheque_date <= business_day + INTERVAL '1 year')),
    CONSTRAINT ck_supplier_payment_cash_day CHECK ((mode = 'CASH' AND corrects_id IS NULL) = (cash_day_total IS NOT NULL))
);
CREATE INDEX idx_supplier_payment_day      ON purchase.payment (branch_id, business_day);
CREATE INDEX idx_supplier_payment_supplier ON purchase.payment (supplier_id, business_day);
CREATE INDEX idx_supplier_payment_cheque   ON purchase.payment (branch_id, cheque_date) WHERE cheque_date IS NOT NULL;

-- 2. Opening balances. Like a payment, a wrong one is taken back by its opposite.
CREATE TABLE purchase.opening (
    id           BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    supplier_id  BIGINT         NOT NULL REFERENCES core.parties(id),
    branch_id    BIGINT         NOT NULL REFERENCES core.branches(id),
    save_key     UUID           NOT NULL UNIQUE,
    business_day DATE           NOT NULL,               -- the day it was entered
    stood_on     DATE           NOT NULL,               -- the day the balance stood at
    pay_by       DATE,
    amount       NUMERIC(14, 2) NOT NULL CHECK (amount <> 0), -- + the shop owed it, - it had paid ahead
    note         VARCHAR(200),
    corrects_id  BIGINT         UNIQUE REFERENCES purchase.opening(id),
    created_at   TIMESTAMPTZ    NOT NULL,
    created_by   VARCHAR(60)    NOT NULL REFERENCES core.users(id),
    CONSTRAINT ck_supplier_opening_days CHECK (stood_on <= business_day AND (pay_by IS NULL OR pay_by >= stood_on)),
    CONSTRAINT ck_supplier_opening_pay_by CHECK (pay_by IS NULL OR (amount > 0 AND corrects_id IS NULL)),
    CONSTRAINT ck_supplier_opening_note CHECK (corrects_id IS NULL OR btrim(COALESCE(note, '')) <> '')
);
CREATE INDEX idx_supplier_opening_day      ON purchase.opening (branch_id, business_day);
CREATE INDEX idx_supplier_opening_supplier ON purchase.opening (supplier_id);

-- 3. The account learns two kinds. corrects_id: only for these two; a BILL_CANCEL finds its bill by bill_id, as before.
ALTER TABLE purchase.account_entry
    ADD COLUMN payment_id  BIGINT UNIQUE REFERENCES purchase.payment(id),
    ADD COLUMN opening_id  BIGINT UNIQUE REFERENCES purchase.opening(id),
    ADD COLUMN corrects_id BIGINT UNIQUE REFERENCES purchase.account_entry(id);
ALTER TABLE purchase.account_entry DROP CONSTRAINT account_entry_kind_check;
ALTER TABLE purchase.account_entry ADD CONSTRAINT account_entry_kind_check CHECK (kind IN ('BILL', 'BILL_CANCEL', 'PAYMENT', 'OPENING'));
ALTER TABLE purchase.account_entry DROP CONSTRAINT ck_purchase_account_kind;
ALTER TABLE purchase.account_entry ADD CONSTRAINT ck_purchase_account_kind CHECK (
    num_nonnulls(bill_id, payment_id, opening_id) = 1 AND CASE kind
        WHEN 'BILL'        THEN bill_id IS NOT NULL AND corrects_id IS NULL AND amount > 0
        WHEN 'BILL_CANCEL' THEN bill_id IS NOT NULL AND corrects_id IS NULL AND amount < 0
        WHEN 'PAYMENT'     THEN payment_id IS NOT NULL AND (corrects_id IS NULL) = (amount < 0)
        ELSE opening_id IS NOT NULL END);

CREATE TABLE purchase.payment_bill (
    payment_id BIGINT         NOT NULL REFERENCES purchase.payment(id),
    entry_id   BIGINT         NOT NULL REFERENCES purchase.account_entry(id),
    amount     NUMERIC(14, 2) NOT NULL CHECK (amount > 0),
    PRIMARY KEY (payment_id, entry_id)
);

CREATE TABLE purchase.payment_print (
    payment_id BIGINT       NOT NULL REFERENCES purchase.payment(id),
    copy_no    INTEGER      NOT NULL CHECK (copy_no >= 1),
    printed_at TIMESTAMPTZ  NOT NULL,
    printed_by VARCHAR(60)  NOT NULL REFERENCES core.users(id),
    PRIMARY KEY (payment_id, copy_no)
);

-- 4. Append-only, for every login.
DO $$
DECLARE
    t TEXT;
BEGIN
    FOREACH t IN ARRAY ARRAY['payment', 'payment_bill', 'payment_print', 'opening'] LOOP
        EXECUTE format('CREATE TRIGGER trg_%1$s_append_only BEFORE UPDATE OR DELETE ON purchase.%1$I
                        FOR EACH ROW EXECUTE FUNCTION purchase.append_only()', t);
        EXECUTE format('CREATE TRIGGER trg_%1$s_no_truncate BEFORE TRUNCATE ON purchase.%1$I
                        FOR EACH STATEMENT EXECUTE FUNCTION purchase.append_only()', t);
    END LOOP;
END $$;

-- 5. The supplier, locked, if their account may change now. An inactive one gets no new balance: it would stand on a party nobody can
--    pay. RETURNS core.parties: the whole row, so the caller copies name and GSTIN as they are under the lock.
CREATE FUNCTION purchase.lock_supplier(p_id BIGINT, p_branch BIGINT)
RETURNS core.parties LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $$
DECLARE
    p core.parties%ROWTYPE;
BEGIN
    SELECT * INTO p FROM core.parties x WHERE x.id = p_id FOR NO KEY UPDATE;
    IF p.id IS NULL OR (p.branch_id IS NOT NULL AND p.branch_id <> p_branch) THEN
        RAISE EXCEPTION 'SUPPLIER_PAYMENT_INVALID' USING ERRCODE = 'CFB09', DETAIL = format('party %s is no supplier of this branch.', p_id);
    END IF;
    IF NOT p.is_active OR NOT p.is_supplier THEN
        RAISE EXCEPTION 'SUPPLIER_INACTIVE' USING ERRCODE = 'CFB11', DETAIL = format('party %s is not an active supplier.', p_id);
    END IF;
    RETURN p;
END;
$$;

-- 6. A payment: who, the supplier as they are now, the opposite of a first one, the cash of the day, our number.
CREATE FUNCTION purchase.guard_payment()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
DECLARE
    o        purchase.payment%ROWTYPE;
    p        core.parties%ROWTYPE;
    v_prefix TEXT;
    v_year   SMALLINT := EXTRACT(YEAR FROM NEW.business_day - INTERVAL '3 months');
    v_no     INTEGER;
BEGIN
    NEW.created_by := purchase.buyer();
    -- The API holds this lock already. Here too, so that no code path can slip a payment past a count of the drawer.
    SELECT r.invoice_prefix INTO v_prefix FROM core.branches r WHERE r.id = NEW.branch_id FOR SHARE;

    IF NEW.corrects_id IS NOT NULL THEN
        SELECT * INTO o FROM purchase.payment x WHERE x.id = NEW.corrects_id;
        IF o.id IS NULL OR o.corrects_id IS NOT NULL OR o.branch_id <> NEW.branch_id OR o.business_day > NEW.business_day THEN
            RAISE EXCEPTION 'SUPPLIER_PAYMENT_INVALID' USING ERRCODE = 'CFB09',
                DETAIL = format('payment %s: only this branch''s own payment can be taken back, and a correction never.', NEW.corrects_id);
        END IF;
        -- The exact opposite: whatever the statement said is replaced.
        NEW.supplier_id := o.supplier_id;
        NEW.mode := o.mode;
        NEW.amount := o.amount;
        NEW.reference := o.reference;
        NEW.cheque_date := o.cheque_date;
    END IF;

    p := purchase.lock_supplier(NEW.supplier_id, NEW.branch_id);
    NEW.created_at := clock_timestamp(); -- after the wait: rows of one supplier carry their times in order
    NEW.supplier_name := p.name;
    NEW.supplier_gstin := NULLIF(btrim(COALESCE(p.gstin, '')), '');
    NEW.supplier_phone := NULLIF(btrim(COALESCE(p.phone, '')), '');
    IF NEW.corrects_id IS NOT NULL AND EXISTS (SELECT 1 FROM purchase.payment x WHERE x.corrects_id = NEW.corrects_id) THEN
        RAISE EXCEPTION 'SUPPLIER_ALREADY_CORRECTED' USING ERRCODE = 'CFB12', DETAIL = format('payment %s was taken back before.', NEW.corrects_id);
    END IF;

    -- Under the supplier's lock, so two branches paying them at once can't both see the smaller sum. A payment taken back comes off the
    -- day it was made, whenever that happens.
    NEW.cash_day_total := CASE WHEN NEW.mode = 'CASH' AND NEW.corrects_id IS NULL THEN NEW.amount + (
        SELECT COALESCE(sum(x.amount), 0) FROM purchase.payment x
        WHERE x.supplier_id = NEW.supplier_id AND x.business_day = NEW.business_day AND x.mode = 'CASH' AND x.corrects_id IS NULL
          AND NOT EXISTS (SELECT 1 FROM purchase.payment c WHERE c.corrects_id = x.id)) END;

    INSERT INTO purchase.payment_number_series AS s (branch_id, fiscal_year, last_no) VALUES (NEW.branch_id, v_year, 1)
    ON CONFLICT (branch_id, fiscal_year) DO UPDATE SET last_no = s.last_no + 1 RETURNING s.last_no INTO v_no;
    NEW.payment_no := COALESCE(v_prefix, left(NEW.branch_id::text, 4)) || '/V' || lpad((v_year % 100)::text, 2, '0')
                      || lpad(((v_year + 1) % 100)::text, 2, '0') || '/' || lpad(v_no::text, 6, '0');
    RETURN NEW;
END;
$$;
CREATE TRIGGER trg_payment_guard BEFORE INSERT ON purchase.payment
    FOR EACH ROW EXECUTE FUNCTION purchase.guard_payment();

-- The account row belongs to the payment, so no code path can forget it.
CREATE FUNCTION purchase.write_payment_entry()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
BEGIN
    INSERT INTO purchase.account_entry (supplier_id, branch_id, business_day, kind, amount, payment_id, corrects_id, created_at, created_by)
    VALUES (NEW.supplier_id, NEW.branch_id, NEW.business_day, 'PAYMENT', CASE WHEN NEW.corrects_id IS NULL THEN -NEW.amount ELSE NEW.amount END,
            NEW.id, (SELECT e.id FROM purchase.account_entry e WHERE e.payment_id = NEW.corrects_id), NEW.created_at, NEW.created_by);
    RETURN NULL;
END;
$$;
CREATE TRIGGER trg_payment_entry AFTER INSERT ON purchase.payment
    FOR EACH ROW EXECUTE FUNCTION purchase.write_payment_entry();

-- 7. What a payment names: only in its own transaction (xmin, explained in 116), a debt of the same supplier that still stands. That no
--    debt is paid twice is the API's check, under the supplier's lock.
CREATE FUNCTION purchase.guard_payment_bill()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM purchase.payment p JOIN purchase.account_entry e ON e.id = NEW.entry_id AND e.supplier_id = p.supplier_id
        WHERE p.id = NEW.payment_id AND p.corrects_id IS NULL AND p.xmin::text::bigint = pg_current_xact_id()::text::bigint % 4294967296
          AND e.kind IN ('BILL', 'OPENING') AND e.amount > 0 AND e.corrects_id IS NULL AND NEW.amount <= e.amount
          AND NOT EXISTS (SELECT 1 FROM purchase.account_entry c WHERE c.corrects_id = e.id OR (c.kind = 'BILL_CANCEL' AND c.bill_id = e.bill_id))) THEN
        RAISE EXCEPTION 'SUPPLIER_PAYMENT_INVALID' USING ERRCODE = 'CFB09',
            DETAIL = format('payment %s can not be given for account row %s.', NEW.payment_id, NEW.entry_id);
    END IF;
    RETURN NEW;
END;
$$;
CREATE TRIGGER trg_payment_bill_guard BEFORE INSERT ON purchase.payment_bill
    FOR EACH ROW EXECUTE FUNCTION purchase.guard_payment_bill();

-- At COMMIT: a payment names no more than its amount.
CREATE FUNCTION purchase.check_payment()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
BEGIN
    IF (SELECT COALESCE(sum(b.amount), 0) FROM purchase.payment_bill b WHERE b.payment_id = NEW.id) > NEW.amount THEN
        RAISE EXCEPTION 'SUPPLIER_PAYMENT_INVALID' USING ERRCODE = 'CFB09', DETAIL = format('payment %s names more than its amount.', NEW.payment_no);
    END IF;
    RETURN NULL;
END;
$$;
CREATE CONSTRAINT TRIGGER trg_payment_check AFTER INSERT ON purchase.payment
    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION purchase.check_payment();

-- 8. A print's number, user and time (as 129), under the supplier's lock. An inactive supplier's old voucher may be printed again.
CREATE FUNCTION purchase.number_payment_print()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
BEGIN
    NEW.printed_by := purchase.buyer();
    PERFORM 1 FROM core.parties p WHERE p.id = (SELECT x.supplier_id FROM purchase.payment x WHERE x.id = NEW.payment_id) FOR NO KEY UPDATE;
    NEW.printed_at := clock_timestamp();
    SELECT COALESCE(max(x.copy_no), 0) + 1 INTO NEW.copy_no FROM purchase.payment_print x WHERE x.payment_id = NEW.payment_id;
    RETURN NEW;
END;
$$;
CREATE TRIGGER trg_payment_print_number BEFORE INSERT ON purchase.payment_print
    FOR EACH ROW EXECUTE FUNCTION purchase.number_payment_print();

-- 9. An opening balance: OWNER and ADMIN, one valid one per supplier.
CREATE FUNCTION purchase.guard_opening()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
DECLARE
    o purchase.opening%ROWTYPE;
BEGIN
    NEW.created_by := NULLIF(current_setting('app.current_user_id', true), '');
    IF NOT EXISTS (SELECT 1 FROM core.users u WHERE u.id = NEW.created_by AND u.is_active AND u.role IN ('OWNER', 'ADMIN')) THEN
        RAISE EXCEPTION 'PURCHASE_ROLE_NOT_ALLOWED' USING ERRCODE = 'CFB02', DETAIL = 'opening balance of a supplier.';
    END IF;
    IF NEW.corrects_id IS NOT NULL THEN
        SELECT * INTO o FROM purchase.opening x WHERE x.id = NEW.corrects_id;
        IF o.id IS NULL OR o.corrects_id IS NOT NULL THEN
            RAISE EXCEPTION 'SUPPLIER_PAYMENT_INVALID' USING ERRCODE = 'CFB09', DETAIL = format('opening %s can not be taken back.', NEW.corrects_id);
        END IF;
        NEW.supplier_id := o.supplier_id;
        NEW.amount := -o.amount;
        NEW.stood_on := o.stood_on;
        NEW.pay_by := NULL;
    END IF;
    PERFORM purchase.lock_supplier(NEW.supplier_id, NEW.branch_id);
    NEW.created_at := clock_timestamp();
    IF NEW.corrects_id IS NOT NULL THEN
        IF EXISTS (SELECT 1 FROM purchase.opening x WHERE x.corrects_id = NEW.corrects_id) THEN
            RAISE EXCEPTION 'SUPPLIER_ALREADY_CORRECTED' USING ERRCODE = 'CFB12', DETAIL = format('opening %s was taken back before.', NEW.corrects_id);
        END IF;
    ELSIF EXISTS (SELECT 1 FROM purchase.opening x WHERE x.supplier_id = NEW.supplier_id AND x.corrects_id IS NULL
                    AND NOT EXISTS (SELECT 1 FROM purchase.opening c WHERE c.corrects_id = x.id)) THEN
        RAISE EXCEPTION 'SUPPLIER_OPENING_EXISTS' USING ERRCODE = 'CFB10', DETAIL = format('supplier %s has an opening balance.', NEW.supplier_id);
    END IF;
    RETURN NEW;
END;
$$;
CREATE TRIGGER trg_opening_guard BEFORE INSERT ON purchase.opening
    FOR EACH ROW EXECUTE FUNCTION purchase.guard_opening();

CREATE FUNCTION purchase.write_opening_entry()
RETURNS TRIGGER LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
BEGIN
    INSERT INTO purchase.account_entry (supplier_id, branch_id, business_day, kind, amount, opening_id, corrects_id, created_at, created_by)
    VALUES (NEW.supplier_id, NEW.branch_id, NEW.business_day, 'OPENING', NEW.amount, NEW.id,
            (SELECT e.id FROM purchase.account_entry e WHERE e.opening_id = NEW.corrects_id), NEW.created_at, NEW.created_by);
    RETURN NULL;
END;
$$;
CREATE TRIGGER trg_opening_entry AFTER INSERT ON purchase.opening
    FOR EACH ROW EXECUTE FUNCTION purchase.write_opening_entry();

-- 10. A bill is not cancelled while its supplier is inactive: a paid bill would leave an advance on a party nobody can use. The guard of
--     132 with that one check. CFB03 is a code the previous API version knows (this version says it more clearly itself).
CREATE OR REPLACE FUNCTION purchase.guard_cancel()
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
    IF NOT EXISTS (SELECT 1 FROM core.parties p WHERE p.id = b.supplier_id AND p.is_active AND p.is_supplier) THEN
        RAISE EXCEPTION 'PURCHASE_BILL_INVALID' USING ERRCODE = 'CFB03', DETAIL = format('supplier %s of bill %s is not active.', b.supplier_id, b.bill_no);
    END IF;
    INSERT INTO purchase.account_entry (supplier_id, branch_id, business_day, kind, amount, bill_id, created_at, created_by)
    VALUES (b.supplier_id, b.branch_id, NEW.business_day, 'BILL_CANCEL', -b.total_amount, b.id, NEW.cancelled_at, NEW.cancelled_by);
    RETURN NEW;
END;
$$;

-- 11. The cost of a piece from a bill is the bill's (review of 132). guard_tag works it out again when the net weight changes; in every
--     other update the stored cost stays, whatever else that update changes. Not refused: the previous API version sends the cost along.
CREATE FUNCTION purchase.keep_tag_cost()
RETURNS TRIGGER LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $$
BEGIN
    NEW.cost_amount := OLD.cost_amount;
    RETURN NEW;
END;
$$;
CREATE TRIGGER trg_tag_purchase_cost BEFORE UPDATE ON inventory.tag
    FOR EACH ROW WHEN (OLD.purchase_line_id IS NOT NULL AND NEW.net_wt = OLD.net_wt AND NEW.cost_amount IS DISTINCT FROM OLD.cost_amount)
    EXECUTE FUNCTION purchase.keep_tag_cost();

-- 12. Day close (D21): cash for a supplier is out of the drawer. New parts of the expected amount; 0 on every stored count.
ALTER TABLE cash.count
    ADD COLUMN suppliers_out  NUMERIC(14, 2) NOT NULL DEFAULT 0,   -- cash paid to suppliers
    ADD COLUMN suppliers_in   NUMERIC(14, 2) NOT NULL DEFAULT 0,   -- cash payments taken back
    ADD COLUMN suppliers_seen INTEGER NOT NULL DEFAULT 0 CHECK (suppliers_seen >= 0);
ALTER TABLE cash.count DROP CONSTRAINT ck_cash_count_expected;
ALTER TABLE cash.count ADD CONSTRAINT ck_cash_count_expected
    CHECK (expected = opening + late + bills_cash - refunds_cash + receipts_in - receipts_out - suppliers_out + suppliers_in + other_in - other_out);

-- 13. The evening summary (D23) tells each of the two once.
ALTER TABLE summary.day_item DROP CONSTRAINT ck_day_item_kind;
ALTER TABLE summary.day_item ADD CONSTRAINT ck_day_item_kind
    CHECK (kind IN ('BILL', 'VOID', 'CLOSING', 'COUNT', 'ESTIMATE', 'RECEIPT', 'OPENING', 'WEIGHING', 'SENT_OUT', 'GOLD_BACK', 'GOLD_USED',
                    'PURCHASE', 'PURCHASE_CANCEL', 'LINE_CLOSED', 'SUPPLIER_PAYMENT', 'SUPPLIER_OPENING'));

-- 14. D17: the app adds rows; the numbers come only from the trigger. AppRoleCheck lists the same.
REVOKE INSERT, UPDATE, DELETE ON purchase.payment_number_series FROM caratflow_app;
REVOKE UPDATE, DELETE ON purchase.payment, purchase.payment_bill, purchase.payment_print, purchase.opening FROM caratflow_app;
REVOKE EXECUTE ON ALL ROUTINES IN SCHEMA purchase FROM PUBLIC;

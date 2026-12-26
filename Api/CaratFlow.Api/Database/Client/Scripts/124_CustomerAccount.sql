-- ============================================================================
-- Udhaar (D24): a known customer pays part of a bill now and the rest later, and the shop always knows who owes what.
--
--     ledger.account_entry   the customer's account: one row per thing that changed what they owe. + they owe more, - less.
--                            The balance is ALWAYS sum(amount); it is stored nowhere. Below 0: the shop owes the customer.
--     ledger.receipt         money received from a customer (IN) or a customer's credit paid back (OUT), with its own number
--                            per branch and financial year: PPPP/RYYYY/NNNNNN. A mistake is corrected by an opposite receipt.
--     ledger.receipt_bill    which debts a receipt was given for. It names the ACCOUNT ROW of the debt, never the invoice: a
--                            foreign key to the invoice would lock the bill's row, and a void (bill first, then customer) and
--                            a receipt (customer first, then bill) could then wait for each other for ever.
--
-- What the database guarantees (for every login):
--     1. the three tables are never updated, deleted or truncated (CFL01);
--     2. rows are written by an active user with the right role, and "who" and "when" come from the session (CFL02);
--     3. a correction is the exact opposite of a row that is not itself a correction, once (CFL03);
--     4. one valid opening balance per customer (CFL04);
--     5. a receipt and its account row always come together, and what it names is a debt of the same customer (CFL05);
--     6. a bill never takes the customer above credit_limit_inr, and never more credit is paid back than there is (CFL06);
--     7. at COMMIT: a POSTED bill with a balance has exactly its account row (CFV02), a VOID one also the opposite row
--        (CFV07). Codes the previous API version knows: its void of such a bill is refused, not half done.
-- Rows 2, 3, 4 and 6 are safe with several counters: the guard takes the customer's row (FOR NO KEY UPDATE) first.
--
-- FINE GOLD LATER (D24, not built): add nullable metal_type and fine_wt NUMERIC(12,3) DEFAULT 0 to account_entry, and widen
-- ck_account_entry_amount to "amount or fine_wt is not 0". Stored rows stay as they are: rupees only.
--
-- Backward compatible (AGENTS.md): new tables; new columns with defaults; wider CHECKs. No bill with a balance can exist yet
-- (every API version so far refuses one): step 1 stops the migration if there is one anyway.
-- LIMIT (as in 103 / 109 / 116 / 120): the owner login can DISABLE TRIGGER; caratflow_app can't (D17).
-- ============================================================================

-- 1. A posted bill with a balance and no account row would be lost money. None can exist; if one does, a person must look.
DO $$
DECLARE
    v_bills TEXT;
BEGIN
    SELECT string_agg(invoice_no, ', ' ORDER BY id) INTO v_bills
    FROM sales.invoice WHERE status = 'POSTED' AND net_payable <> paid_total;
    IF v_bills IS NOT NULL THEN
        RAISE EXCEPTION 'Migration 124 stopped: posted bills with a balance exist, but no version could post them: %', v_bills;
    END IF;
END $$;

-- 2. "Rest on udhaar", asked for by the counter and kept on the draft. Without it an underpaid bill is refused as before.
ALTER TABLE sales.invoice ADD COLUMN rest_on_udhaar BOOLEAN NOT NULL DEFAULT FALSE;

-- 3. Receipt numbers, as the invoice numbers (112): the row lock serializes the counters, a rollback gives the number back.
CREATE TABLE ledger.receipt_number_series (
    branch_id   BIGINT   NOT NULL REFERENCES core.branches(id),
    fiscal_year SMALLINT NOT NULL CHECK (fiscal_year BETWEEN 2020 AND 2100),
    last_no     INTEGER  NOT NULL CHECK (last_no BETWEEN 1 AND 999999),
    PRIMARY KEY (branch_id, fiscal_year)
);

-- 4. Receipts. One mode each: cash and UPI together are two receipts, so each amount has its own number and reference.
CREATE TABLE ledger.receipt (
    id                BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    branch_id         BIGINT         NOT NULL REFERENCES core.branches(id),
    receipt_no        VARCHAR(17)    NOT NULL UNIQUE CHECK (receipt_no ~ '^[A-Z]{1,4}/R[0-9]{4}/[0-9]{6}$'),
    fiscal_year       SMALLINT       NOT NULL,
    receipt_date      DATE           NOT NULL,               -- Indian day, from the API clock (read once)
    party_id          BIGINT         NOT NULL REFERENCES core.parties(id),
    party_name        VARCHAR(200)   NOT NULL,               -- as printed: a later edit of the customer changes no receipt
    party_phone       VARCHAR(20),
    direction         VARCHAR(3)     NOT NULL CHECK (direction IN ('IN', 'OUT')),
    mode              VARCHAR(10)    NOT NULL CHECK (mode IN ('CASH', 'CARD', 'UPI', 'BANK', 'CHEQUE')),
    amount            NUMERIC(14, 2) NOT NULL CHECK (amount > 0),
    reference         VARCHAR(60),
    note              VARCHAR(200),
    corrects_id       BIGINT         UNIQUE REFERENCES ledger.receipt(id), -- at most one correction per receipt
    receipt_key       UUID           NOT NULL UNIQUE,        -- made by the browser: a repeat after a lost answer
    -- The shop as it was, as on a bill (113).
    seller_name       VARCHAR(200),
    seller_legal_name VARCHAR(200),
    seller_address    TEXT,
    seller_phone      VARCHAR(20),
    seller_gstin      VARCHAR(15),
    created_at        TIMESTAMPTZ    NOT NULL DEFAULT clock_timestamp(),
    created_by        VARCHAR(60)    NOT NULL REFERENCES core.users(id)
                                     DEFAULT NULLIF(current_setting('app.current_user_id', true), ''),
    CONSTRAINT ck_receipt_reference CHECK (mode NOT IN ('UPI', 'BANK', 'CHEQUE') OR btrim(COALESCE(reference, '')) <> ''),
    -- Paid back and corrected: always with a reason.
    CONSTRAINT ck_receipt_note CHECK ((direction = 'IN' AND corrects_id IS NULL) OR btrim(COALESCE(note, '')) <> ''),
    CONSTRAINT ck_receipt_fiscal_year CHECK (fiscal_year = EXTRACT(YEAR FROM receipt_date - INTERVAL '3 months')),
    CONSTRAINT ck_receipt_no_year CHECK (
        substr(receipt_no, strpos(receipt_no, '/') + 2, 4)
        = lpad((fiscal_year % 100)::text, 2, '0') || lpad(((fiscal_year + 1) % 100)::text, 2, '0'))
);

CREATE INDEX idx_receipt_branch_date ON ledger.receipt (branch_id, receipt_date);
-- Cash of one person in one day, all branches (section 186): by customer, or by phone.
CREATE INDEX idx_receipt_party_date ON ledger.receipt (party_id, receipt_date);
CREATE INDEX idx_receipt_phone_date ON ledger.receipt (party_phone, receipt_date) WHERE party_phone IS NOT NULL;

-- 5. The account. Rows of one customer are written under that customer's row lock, so their ids are in the order they happened.
CREATE TABLE ledger.account_entry (
    id           BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    party_id     BIGINT         NOT NULL REFERENCES core.parties(id),
    branch_id    BIGINT         NOT NULL REFERENCES core.branches(id),
    business_day DATE           NOT NULL,                    -- Indian day, from the API clock
    kind         VARCHAR(10)    NOT NULL CHECK (kind IN ('OPENING', 'BILL', 'BILL_VOID', 'RECEIPT', 'PAID_BACK')),
    amount       NUMERIC(14, 2) NOT NULL,
    invoice_id   BIGINT         REFERENCES sales.invoice(id),
    receipt_id   BIGINT         UNIQUE REFERENCES ledger.receipt(id),
    corrects_id  BIGINT         UNIQUE REFERENCES ledger.account_entry(id),
    owed_since   DATE,                                       -- OPENING: how old the debt is
    note         VARCHAR(200),
    created_at   TIMESTAMPTZ    NOT NULL DEFAULT clock_timestamp(),
    created_by   VARCHAR(60)    NOT NULL REFERENCES core.users(id)
                                DEFAULT NULLIF(current_setting('app.current_user_id', true), ''),
    CONSTRAINT ck_account_entry_amount CHECK (amount <> 0),
    -- Which document stands behind each kind, which way it goes, and what a correction is.
    CONSTRAINT ck_account_entry_kind CHECK (CASE kind
        WHEN 'BILL'      THEN invoice_id IS NOT NULL AND receipt_id IS NULL AND corrects_id IS NULL AND amount > 0
        WHEN 'BILL_VOID' THEN invoice_id IS NOT NULL AND receipt_id IS NULL AND corrects_id IS NOT NULL AND amount < 0
        WHEN 'RECEIPT'   THEN invoice_id IS NULL AND receipt_id IS NOT NULL AND (corrects_id IS NULL) = (amount < 0)
        WHEN 'PAID_BACK' THEN invoice_id IS NULL AND receipt_id IS NOT NULL AND (corrects_id IS NULL) = (amount > 0)
        ELSE invoice_id IS NULL AND receipt_id IS NULL END),
    CONSTRAINT ck_account_entry_opening CHECK (
        (owed_since IS NOT NULL) = (kind = 'OPENING' AND corrects_id IS NULL) AND (owed_since IS NULL OR owed_since <= business_day)),
    CONSTRAINT ck_account_entry_note CHECK (kind <> 'OPENING' OR corrects_id IS NULL OR btrim(COALESCE(note, '')) <> '')
);

-- INCLUDE (PostgreSQL 11+): the amount is stored in the index too, so a balance is summed without visiting the table.
CREATE INDEX idx_account_entry_party ON ledger.account_entry (party_id, id) INCLUDE (amount);
CREATE INDEX idx_account_entry_day   ON ledger.account_entry (branch_id, business_day);
CREATE UNIQUE INDEX ux_account_entry_invoice ON ledger.account_entry (invoice_id, kind) WHERE invoice_id IS NOT NULL;

-- 6. What a receipt was given for. What is left of the receipt is "on account": it pays the oldest debts first.
CREATE TABLE ledger.receipt_bill (
    receipt_id BIGINT         NOT NULL REFERENCES ledger.receipt(id),
    entry_id   BIGINT         NOT NULL REFERENCES ledger.account_entry(id),
    amount     NUMERIC(14, 2) NOT NULL CHECK (amount > 0),
    PRIMARY KEY (receipt_id, entry_id)
);

CREATE INDEX idx_receipt_bill_entry ON ledger.receipt_bill (entry_id);

-- 7. Append-only, for every login.
CREATE OR REPLACE FUNCTION ledger.append_only()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'ACCOUNT_APPEND_ONLY' USING ERRCODE = 'CFL01',
        DETAIL = format('%s.%s is append-only: %s is not allowed.', TG_TABLE_SCHEMA, TG_TABLE_NAME, TG_OP);
END;
$$;

DO $$
DECLARE
    t TEXT;
BEGIN
    FOREACH t IN ARRAY ARRAY['account_entry', 'receipt', 'receipt_bill'] LOOP
        EXECUTE format('CREATE TRIGGER trg_%1$s_append_only BEFORE UPDATE OR DELETE ON ledger.%1$I
                        FOR EACH ROW EXECUTE FUNCTION ledger.append_only()', t);
        EXECUTE format('CREATE TRIGGER trg_%1$s_no_truncate BEFORE TRUNCATE ON ledger.%1$I
                        FOR EACH STATEMENT EXECUTE FUNCTION ledger.append_only()', t);
    END LOOP;
END $$;

-- 8. A receipt: its role, and what it corrects.
CREATE OR REPLACE FUNCTION ledger.guard_receipt()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
DECLARE
    v_role TEXT;
    o      ledger.receipt%ROWTYPE;
BEGIN
    -- Who and when come from the session, never from the statement.
    NEW.created_by := NULLIF(current_setting('app.current_user_id', true), '');
    NEW.created_at := clock_timestamp();
    SELECT u.role INTO v_role FROM core.users u WHERE u.id = NEW.created_by AND u.is_active;
    IF v_role IS NULL OR v_role NOT IN ('OWNER', 'ADMIN', 'MANAGER', 'CASHIER')
       OR ((NEW.direction = 'OUT' OR NEW.corrects_id IS NOT NULL) AND v_role = 'CASHIER') THEN
        RAISE EXCEPTION 'ACCOUNT_ROLE_NOT_ALLOWED' USING ERRCODE = 'CFL02',
            DETAIL = format('receipt %s by role %s.', NEW.direction, COALESCE(v_role, 'none'));
    END IF;

    IF NEW.corrects_id IS NOT NULL THEN
        SELECT * INTO o FROM ledger.receipt WHERE id = NEW.corrects_id;
        IF o.id IS NULL OR o.corrects_id IS NOT NULL OR o.branch_id <> NEW.branch_id OR o.party_id <> NEW.party_id
           OR o.mode <> NEW.mode OR o.amount <> NEW.amount OR o.direction = NEW.direction OR o.receipt_date > NEW.receipt_date THEN
            RAISE EXCEPTION 'ACCOUNT_CORRECTION_INVALID' USING ERRCODE = 'CFL03',
                DETAIL = format('receipt %s: a correction is the opposite direction of the same branch, customer, mode and amount, of a receipt that is not itself a correction.', NEW.corrects_id);
        END IF;
    END IF;
    RETURN NEW;
END;
$$;

CREATE TRIGGER trg_receipt_guard BEFORE INSERT ON ledger.receipt
    FOR EACH ROW EXECUTE FUNCTION ledger.guard_receipt();

-- 9. An account row: role, document, correction, one opening, the limit. The customer's row is locked first, so the sums
--    below can't miss a row another counter is writing (each statement of this function sees what was committed before it).
CREATE OR REPLACE FUNCTION ledger.guard_entry()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
DECLARE
    v_role    TEXT;
    v_limit   NUMERIC;
    v_balance NUMERIC;
    o         ledger.account_entry%ROWTYPE;
    r         ledger.receipt%ROWTYPE;
BEGIN
    NEW.created_by := NULLIF(current_setting('app.current_user_id', true), '');
    NEW.created_at := clock_timestamp();
    SELECT u.role INTO v_role FROM core.users u WHERE u.id = NEW.created_by AND u.is_active;
    -- Receipts, corrected and paid back ones, were checked by guard_receipt (a row here must match its receipt, below).
    IF v_role IS NULL OR v_role NOT IN ('OWNER', 'ADMIN', 'MANAGER', 'CASHIER')
       OR (NEW.kind = 'OPENING' AND v_role NOT IN ('OWNER', 'ADMIN')) THEN
        RAISE EXCEPTION 'ACCOUNT_ROLE_NOT_ALLOWED' USING ERRCODE = 'CFL02',
            DETAIL = format('a %s row by role %s.', NEW.kind, COALESCE(v_role, 'none'));
    END IF;

    SELECT p.credit_limit_inr INTO v_limit FROM core.parties p WHERE p.id = NEW.party_id FOR NO KEY UPDATE;
    SELECT COALESCE(sum(e.amount), 0) INTO v_balance FROM ledger.account_entry e WHERE e.party_id = NEW.party_id;

    IF NEW.corrects_id IS NOT NULL THEN
        SELECT * INTO o FROM ledger.account_entry WHERE id = NEW.corrects_id;
        IF o.id IS NULL OR o.corrects_id IS NOT NULL OR o.party_id <> NEW.party_id OR o.amount <> -NEW.amount
           OR o.kind <> (CASE NEW.kind WHEN 'BILL_VOID' THEN 'BILL' ELSE NEW.kind END) -- brackets: IF would end at a bare THEN
           OR o.invoice_id IS DISTINCT FROM NEW.invoice_id THEN
            RAISE EXCEPTION 'ACCOUNT_CORRECTION_INVALID' USING ERRCODE = 'CFL03',
                DETAIL = format('row %s: a correction is the exact opposite of a row that is not itself a correction.', NEW.corrects_id);
        END IF;
    ELSIF NEW.kind = 'OPENING' AND EXISTS (
            SELECT 1 FROM ledger.account_entry e
            WHERE e.party_id = NEW.party_id AND e.kind = 'OPENING' AND e.corrects_id IS NULL
              AND NOT EXISTS (SELECT 1 FROM ledger.account_entry c WHERE c.corrects_id = e.id)) THEN
        RAISE EXCEPTION 'OPENING_EXISTS' USING ERRCODE = 'CFL04',
            DETAIL = format('customer %s has an opening balance.', NEW.party_id);
    ELSIF NEW.kind = 'BILL' AND v_balance + NEW.amount > v_limit THEN
        RAISE EXCEPTION 'UDHAAR_OVER_LIMIT' USING ERRCODE = 'CFL06',
            DETAIL = format('customer %s: balance %s + %s is above %s.', NEW.party_id, v_balance, NEW.amount, v_limit);
    ELSIF NEW.kind = 'PAID_BACK' AND v_balance + NEW.amount > 0 THEN
        RAISE EXCEPTION 'CREDIT_TOO_SMALL' USING ERRCODE = 'CFL06',
            DETAIL = format('customer %s: %s paid back of a balance of %s.', NEW.party_id, NEW.amount, v_balance);
    END IF;

    IF NEW.receipt_id IS NOT NULL THEN
        SELECT * INTO r FROM ledger.receipt WHERE id = NEW.receipt_id;
        IF r.party_id <> NEW.party_id OR r.branch_id <> NEW.branch_id OR r.receipt_date <> NEW.business_day
           OR NEW.amount <> (CASE r.direction WHEN 'IN' THEN -r.amount ELSE r.amount END)
           OR NEW.kind <> (CASE WHEN (r.direction = 'IN') = (r.corrects_id IS NULL) THEN 'RECEIPT' ELSE 'PAID_BACK' END)
           -- A correction names the account row of the receipt its receipt corrects.
           OR (SELECT e.receipt_id FROM ledger.account_entry e WHERE e.id = NEW.corrects_id) IS DISTINCT FROM r.corrects_id THEN
            RAISE EXCEPTION 'ACCOUNT_RECEIPT_MISMATCH' USING ERRCODE = 'CFL05',
                DETAIL = format('the account row differs from receipt %s.', NEW.receipt_id);
        END IF;
    END IF;
    RETURN NEW;
END;
$$;

CREATE TRIGGER trg_account_entry_guard BEFORE INSERT ON ledger.account_entry
    FOR EACH ROW EXECUTE FUNCTION ledger.guard_entry();

-- 10. What a receipt names: written only with the receipt (xmin, explained in 116), a debt of the same customer that was
--     not taken back. That no debt is paid twice is the API's check, under the customer's lock.
CREATE OR REPLACE FUNCTION ledger.guard_receipt_bill()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
BEGIN
    IF NOT EXISTS (
        SELECT 1
        FROM ledger.receipt r
        JOIN ledger.account_entry e ON e.id = NEW.entry_id AND e.party_id = r.party_id
        WHERE r.id = NEW.receipt_id AND r.direction = 'IN' AND r.corrects_id IS NULL
          AND r.xmin::text::bigint = pg_current_xact_id()::text::bigint % 4294967296
          AND e.amount > 0 AND e.corrects_id IS NULL AND NEW.amount <= e.amount
          AND NOT EXISTS (SELECT 1 FROM ledger.account_entry c WHERE c.corrects_id = e.id)) THEN
        RAISE EXCEPTION 'ACCOUNT_RECEIPT_MISMATCH' USING ERRCODE = 'CFL05',
            DETAIL = format('receipt %s can not be given for account row %s.', NEW.receipt_id, NEW.entry_id);
    END IF;
    RETURN NEW;
END;
$$;

CREATE TRIGGER trg_receipt_bill_guard BEFORE INSERT ON ledger.receipt_bill
    FOR EACH ROW EXECUTE FUNCTION ledger.guard_receipt_bill();

-- 11. At COMMIT: a receipt has its account row, and names no more than its amount.
CREATE OR REPLACE FUNCTION ledger.check_receipt()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM ledger.account_entry WHERE receipt_id = NEW.id)
       OR (SELECT COALESCE(sum(amount), 0) FROM ledger.receipt_bill WHERE receipt_id = NEW.id) > NEW.amount THEN
        RAISE EXCEPTION 'ACCOUNT_RECEIPT_MISMATCH' USING ERRCODE = 'CFL05',
            DETAIL = format('receipt %s has no account row, or names more than its amount.', NEW.id);
    END IF;
    RETURN NULL;
END;
$$;

CREATE CONSTRAINT TRIGGER trg_receipt_check AFTER INSERT ON ledger.receipt
    DEFERRABLE INITIALLY DEFERRED
    FOR EACH ROW EXECUTE FUNCTION ledger.check_receipt();

-- 12. At COMMIT: the bill and the account agree, from both sides. The WHEN of the first trigger keeps a bill paid in full
--     exactly as fast as before: nothing is queued for it. (Triggers run in name order: "with_rest" comes after the checks of
--     112 and 116, whose errors say more.)
CREATE OR REPLACE FUNCTION ledger.check_bill()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
DECLARE
    h      sales.invoice%ROWTYPE;
    v_rest NUMERIC;
    v_bill BIGINT;
    v_void BIGINT;
    v_rows INTEGER;
BEGIN
    -- to_jsonb: one function for two tables, and only one of them has the column invoice_id.
    SELECT * INTO h FROM sales.invoice
    WHERE id = COALESCE((to_jsonb(NEW) ->> 'invoice_id')::bigint, (to_jsonb(NEW) ->> 'id')::bigint);
    v_rest := h.net_payable - h.paid_total;

    SELECT count(*) INTO v_rows FROM ledger.account_entry WHERE invoice_id = h.id;
    SELECT e.id INTO v_bill FROM ledger.account_entry e
    WHERE e.invoice_id = h.id AND e.kind = 'BILL' AND e.amount = v_rest AND e.party_id = h.party_id
      AND e.branch_id = h.branch_id AND e.business_day = h.invoice_date AND h.rest_on_udhaar;
    SELECT e.id INTO v_void FROM ledger.account_entry e
    WHERE e.invoice_id = h.id AND e.kind = 'BILL_VOID' AND e.corrects_id = v_bill;

    IF h.status = 'VOID' THEN
        IF v_rows <> (CASE WHEN v_rest = 0 THEN 0 ELSE 2 END) OR (v_rest <> 0 AND v_void IS NULL) THEN
            RAISE EXCEPTION 'INVOICE_VOID_INCOMPLETE' USING ERRCODE = 'CFV07',
                DETAIL = format('invoice id %s: its balance of %s was not taken off the account.', h.id, v_rest);
        END IF;
    ELSIF h.status <> 'POSTED' OR v_rows <> (CASE WHEN v_rest = 0 THEN 0 ELSE 1 END) OR (v_rest <> 0 AND v_bill IS NULL) THEN
        IF h.status = 'POSTED' OR v_rows > 0 THEN
            RAISE EXCEPTION 'INVOICE_INCOMPLETE' USING ERRCODE = 'CFV02',
                DETAIL = format('invoice id %s (%s): balance %s and its %s account row(s) differ.', h.id, h.status, v_rest, v_rows);
        END IF;
    END IF;
    RETURN NULL;
END;
$$;

CREATE CONSTRAINT TRIGGER trg_invoice_with_rest_check
    AFTER INSERT OR UPDATE OF status ON sales.invoice
    DEFERRABLE INITIALLY DEFERRED
    FOR EACH ROW WHEN (NEW.status IN ('POSTED', 'VOID') AND NEW.net_payable <> NEW.paid_total)
    EXECUTE FUNCTION ledger.check_bill();
CREATE CONSTRAINT TRIGGER trg_account_entry_bill_check
    AFTER INSERT ON ledger.account_entry
    DEFERRABLE INITIALLY DEFERRED
    FOR EACH ROW WHEN (NEW.invoice_id IS NOT NULL)
    EXECUTE FUNCTION ledger.check_bill();

-- 13. D17. The schema and its default privileges are from 001 and 111; append-only tables give UPDATE and DELETE back.
--     No EXECUTE for PUBLIC (a trigger needs none).
REVOKE UPDATE, DELETE ON ledger.account_entry, ledger.receipt, ledger.receipt_bill FROM caratflow_app;
REVOKE DELETE ON ledger.receipt_number_series FROM caratflow_app;
REVOKE EXECUTE ON ALL ROUTINES IN SCHEMA ledger FROM PUBLIC;

-- 14. Day close (D21): cash receipts are in the drawer. New parts of the expected amount; 0 on every stored count.
ALTER TABLE cash.count
    ADD COLUMN receipts_in   NUMERIC(14, 2) NOT NULL DEFAULT 0,          -- cash received from customers (ledger.receipt IN)
    ADD COLUMN receipts_out  NUMERIC(14, 2) NOT NULL DEFAULT 0,          -- cash paid back, and corrected cash receipts (OUT)
    ADD COLUMN receipts_seen INTEGER NOT NULL DEFAULT 0 CHECK (receipts_seen >= 0);
ALTER TABLE cash.count DROP CONSTRAINT ck_cash_count_expected;
ALTER TABLE cash.count ADD CONSTRAINT ck_cash_count_expected
    CHECK (expected = opening + late + bills_cash - refunds_cash + receipts_in - receipts_out + other_in - other_out);

-- 15. Evening summary (D23): receipts and opening balances are counted too, each in one summary only.
ALTER TABLE summary.day_item DROP CONSTRAINT day_item_kind_check;
ALTER TABLE summary.day_item ADD CONSTRAINT ck_day_item_kind
    CHECK (kind IN ('BILL', 'VOID', 'CLOSING', 'COUNT', 'ESTIMATE', 'RECEIPT', 'OPENING'));

-- 16. Change history (D15). Append-only, attached so the owner sees them in the same report (as 116 and 120).
CALL audit.attach_row_history('ledger.account_entry');
CALL audit.attach_row_history('ledger.receipt');
CALL audit.attach_row_history('ledger.receipt_bill');

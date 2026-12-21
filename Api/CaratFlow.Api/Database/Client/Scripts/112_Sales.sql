-- ============================================================================
-- Sales invoices: header, tag lines, old-gold exchange, payments, and the per-branch number series.
--
-- What the database checks here is only maths that no tax rule can change:
--     * weights add up exactly as on the tag (net = gross - stone, fine = round(net * touch / 100, 3));
--     * metal value = round(net_wt * rate, 2); each GST amount = round(taxable * pct / 100, 2);
--     * a line is either intra-state (CGST + SGST) or inter-state (IGST), never both;
--     * at POST: header totals equal the sums of the lines and payments (checked at COMMIT).
-- What it does NOT check: the ORDER of the bill steps (discount before or after making, old gold before or
-- after GST, round-off). That lives in one C# class (BillCalculator), versioned by tax_rule_version and
-- covered by the golden-bill tests, so a CA answer changes one class and the tests, not the schema.
-- Legal limits (cash under section 186 of the Income-tax Act 2025, PAN under Rule 159, recipient details
-- under GST rule 46) are also enforced in C#: they are thresholds that can change, not maths.
--
-- Lifecycle: DRAFT (held bill, no number, tags NOT claimed) -> POSTED (number taken, tags claimed, same
-- transaction) -> VOID (owner only, D6; tag release comes with the void migration).
--
-- Errors (class 'CF', mapped by PostgresErrorMap):
--     CFV01 INVOICE_TOTALS_MISMATCH  422  posted header totals differ from its lines / payments
--     CFV02 INVOICE_INCOMPLETE       422  posted without a number, a line, or with an unpaid balance and no party
--     CFV03 INVOICE_TAG_NOT_CLAIMED  409  a posted line's tag was not claimed by THIS invoice, or its weights
--                                         differ from the claim (the tag changed between scan and post)
-- Backward compatible: new tables, plus one nullable column on core.branches that no older API reads.
-- ============================================================================

-- 1. Each branch gets a short invoice prefix. GST allows several series under one GSTIN as long as each
--    is consecutive and unique within the financial year; the number may be at most 16 characters.
--    Format PPPP/YYYY/NNNNNN  ->  e.g. MAIN/2627/000123  (4 + 1 + 4 + 1 + 6 = 16).
ALTER TABLE core.branches
    ADD COLUMN invoice_prefix VARCHAR(4) CHECK (invoice_prefix ~ '^[A-Z]{1,4}$');
CREATE UNIQUE INDEX ux_branches_invoice_prefix ON core.branches (invoice_prefix) WHERE invoice_prefix IS NOT NULL;

-- 2. Number counters, one row per branch and financial year (fiscal_year = the April it starts in).
--    Same pattern as inventory.tag_number_series: INSERT .. ON CONFLICT DO UPDATE .. RETURNING inside the
--    POST transaction. The row lock serializes two counters, and a rolled-back post rolls back its number,
--    so the series has no gaps. Only POST takes a number: held drafts never burn one.
CREATE TABLE sales.invoice_number_series (
    branch_id   BIGINT   NOT NULL REFERENCES core.branches(id),
    fiscal_year SMALLINT NOT NULL CHECK (fiscal_year BETWEEN 2020 AND 2100),
    last_no     INTEGER  NOT NULL CHECK (last_no BETWEEN 1 AND 999999),
    PRIMARY KEY (branch_id, fiscal_year)
);

-- 3. Invoice header. Branch-owned (D2). The customer is copied onto the bill (snapshot): a party edited
--    next month must not change a posted invoice, and a walk-in under the legal thresholds needs no party.
CREATE TABLE sales.invoice (
    id                 BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    branch_id          BIGINT         NOT NULL REFERENCES core.branches(id),
    status             VARCHAR(10)    NOT NULL DEFAULT 'DRAFT' CHECK (status IN ('DRAFT', 'POSTED', 'VOID')),
    invoice_no         VARCHAR(16)    UNIQUE CHECK (invoice_no ~ '^[A-Z]{1,4}/[0-9]{4}/[0-9]{6}$'),
    fiscal_year        SMALLINT,
    invoice_date       DATE           NOT NULL,
    -- Customer. party_id is required by C# when the law needs an identity (PAN above Rule 159's limit,
    -- a GSTIN, or a credit balance); otherwise the snapshot fields alone are enough.
    party_id           BIGINT         REFERENCES core.parties(id),
    cust_name          VARCHAR(200),
    cust_phone         VARCHAR(20),
    cust_address       TEXT,
    cust_state_code    VARCHAR(2)     NOT NULL CHECK (cust_state_code ~ '^[0-9]{2}$'),
    cust_gstin         VARCHAR(15)    CHECK (cust_gstin ~ '^[0-9]{2}[A-Z0-9]{13}$'),
    is_inter_state     BOOLEAN        NOT NULL,
    -- Which BillCalculator version priced this bill. Posted bills keep it forever (D6).
    tax_rule_version   VARCHAR(20)    NOT NULL,
    -- Totals. Each is a plain sum or a stored result; the step order is C#'s job (see the top).
    taxable_total      NUMERIC(14, 2) NOT NULL DEFAULT 0 CHECK (taxable_total >= 0),
    cgst_total         NUMERIC(14, 2) NOT NULL DEFAULT 0 CHECK (cgst_total >= 0),
    sgst_total         NUMERIC(14, 2) NOT NULL DEFAULT 0 CHECK (sgst_total >= 0),
    igst_total         NUMERIC(14, 2) NOT NULL DEFAULT 0 CHECK (igst_total >= 0),
    invoice_total      NUMERIC(14, 2) NOT NULL DEFAULT 0 CHECK (invoice_total >= 0),
    old_gold_total     NUMERIC(14, 2) NOT NULL DEFAULT 0 CHECK (old_gold_total >= 0),
    round_off          NUMERIC(4, 2)  NOT NULL DEFAULT 0 CHECK (round_off > -1 AND round_off < 1),
    net_payable        NUMERIC(14, 2) NOT NULL DEFAULT 0,
    paid_total         NUMERIC(14, 2) NOT NULL DEFAULT 0 CHECK (paid_total >= 0),
    remarks            VARCHAR(500),
    -- D6 contract (103): attach_posted_guard checks these columns exist.
    void_reason        TEXT,
    voided_at          TIMESTAMPTZ,
    voided_by          VARCHAR(60)    REFERENCES core.users(id),
    created_at         TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
    created_by         VARCHAR(60)    REFERENCES core.users(id),
    updated_at         TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
    updated_by         VARCHAR(60)    REFERENCES core.users(id),
    row_version        INTEGER        NOT NULL DEFAULT 1,
    -- invoice_total is always taxable value plus the three taxes: true under any step order.
    CONSTRAINT ck_invoice_total CHECK (invoice_total = taxable_total + cgst_total + sgst_total + igst_total),
    CONSTRAINT ck_invoice_tax_kind CHECK (
        CASE WHEN is_inter_state THEN cgst_total = 0 AND sgst_total = 0 ELSE igst_total = 0 END),
    -- A number exists exactly when the bill was posted (a void keeps its number), and its year matches the date.
    CONSTRAINT ck_invoice_numbered CHECK ((status = 'DRAFT') = (invoice_no IS NULL)
                                      AND (invoice_no IS NULL) = (fiscal_year IS NULL)),
    -- Indian financial year: April to March. Shifting the date back 3 months gives the April year.
    CONSTRAINT ck_invoice_fiscal_year CHECK (
        fiscal_year IS NULL OR fiscal_year = EXTRACT(YEAR FROM invoice_date - INTERVAL '3 months')),
    CONSTRAINT ck_invoice_no_year CHECK (
        invoice_no IS NULL OR substr(invoice_no, strpos(invoice_no, '/') + 1, 4)
                              = lpad((fiscal_year % 100)::text, 2, '0') || lpad(((fiscal_year + 1) % 100)::text, 2, '0'))
);

CREATE INDEX idx_sales_invoice_branch_date ON sales.invoice (branch_id, invoice_date DESC);
CREATE INDEX idx_sales_invoice_party       ON sales.invoice (party_id) WHERE party_id IS NOT NULL;
-- Held bills on the counter screen: small, so a partial index keeps it cheap.
CREATE INDEX idx_sales_invoice_drafts      ON sales.invoice (branch_id, updated_at DESC) WHERE status = 'DRAFT';

-- 4. Invoice lines: one per tag (v1 sells tagged pieces only). Weights are copied from the claim at POST.
--    tag_row_version is the tag's row_version the counter priced from: the claim refuses if it changed.
CREATE TABLE sales.invoice_line (
    id              BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    invoice_id      BIGINT         NOT NULL REFERENCES sales.invoice(id) ON DELETE CASCADE,
    line_no         SMALLINT       NOT NULL CHECK (line_no > 0),
    tag_id          BIGINT         NOT NULL REFERENCES inventory.tag(id),
    tag_row_version INTEGER        NOT NULL,
    purity_id       BIGINT         NOT NULL REFERENCES core.metal_purities(id),
    touch_percent   NUMERIC(6, 3)  NOT NULL CHECK (touch_percent > 0 AND touch_percent <= 100),
    hsn_code        VARCHAR(8)     NOT NULL CHECK (hsn_code ~ '^[0-9]{4,8}$'),
    gross_wt        NUMERIC(12, 3) NOT NULL CHECK (gross_wt > 0),
    stone_wt        NUMERIC(12, 3) NOT NULL CHECK (stone_wt >= 0),
    net_wt          NUMERIC(12, 3) NOT NULL CHECK (net_wt > 0),
    fine_wt         NUMERIC(12, 3) NOT NULL,
    daily_rate_id   BIGINT         NOT NULL REFERENCES core.daily_rates(id),
    rate_per_gram   NUMERIC(12, 4) NOT NULL CHECK (rate_per_gram > 0),
    metal_value     NUMERIC(14, 2) NOT NULL,
    making_type     VARCHAR(10)    NOT NULL CHECK (making_type IN ('PER_GRAM', 'PERCENT', 'FIXED')),
    making_value    NUMERIC(14, 4) NOT NULL CHECK (making_value >= 0),
    making_amount   NUMERIC(14, 2) NOT NULL CHECK (making_amount >= 0),
    stone_amount    NUMERIC(14, 2) NOT NULL DEFAULT 0 CHECK (stone_amount >= 0),
    discount_amount NUMERIC(14, 2) NOT NULL DEFAULT 0 CHECK (discount_amount >= 0),
    taxable_value   NUMERIC(14, 2) NOT NULL CHECK (taxable_value >= 0),
    tax_rule_id     BIGINT         NOT NULL REFERENCES core.tax_rules(id),
    cgst_percent    NUMERIC(5, 2)  NOT NULL DEFAULT 0 CHECK (cgst_percent >= 0),
    sgst_percent    NUMERIC(5, 2)  NOT NULL DEFAULT 0 CHECK (sgst_percent >= 0),
    igst_percent    NUMERIC(5, 2)  NOT NULL DEFAULT 0 CHECK (igst_percent >= 0),
    cgst_amount     NUMERIC(14, 2) NOT NULL DEFAULT 0,
    sgst_amount     NUMERIC(14, 2) NOT NULL DEFAULT 0,
    igst_amount     NUMERIC(14, 2) NOT NULL DEFAULT 0,
    line_total      NUMERIC(14, 2) NOT NULL,
    created_at      TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
    created_by      VARCHAR(60)    REFERENCES core.users(id),
    updated_at      TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
    updated_by      VARCHAR(60)    REFERENCES core.users(id),
    row_version     INTEGER        NOT NULL DEFAULT 1,
    -- Same weight rules as inventory.tag (110), so a bill can never show weights that don't add up.
    CONSTRAINT ck_line_net   CHECK (net_wt = gross_wt - stone_wt),
    CONSTRAINT ck_line_fine  CHECK (fine_wt = round(net_wt * touch_percent / 100, 3)),
    CONSTRAINT ck_line_metal CHECK (metal_value = round(net_wt * rate_per_gram, 2)),
    -- Making: only the FIXED case is rule-free. Per-gram on net or gross weight is a jeweller question.
    CONSTRAINT ck_line_making_fixed CHECK (making_type <> 'FIXED' OR making_amount = making_value),
    CONSTRAINT ck_line_tax_kind CHECK (igst_percent = 0 OR (cgst_percent = 0 AND sgst_percent = 0)),
    CONSTRAINT ck_line_cgst CHECK (cgst_amount = round(taxable_value * cgst_percent / 100, 2)),
    CONSTRAINT ck_line_sgst CHECK (sgst_amount = round(taxable_value * sgst_percent / 100, 2)),
    CONSTRAINT ck_line_igst CHECK (igst_amount = round(taxable_value * igst_percent / 100, 2)),
    CONSTRAINT ck_line_total CHECK (line_total = taxable_value + cgst_amount + sgst_amount + igst_amount),
    UNIQUE (invoice_id, line_no),
    UNIQUE (invoice_id, tag_id)
);

CREATE INDEX idx_sales_invoice_line_tag ON sales.invoice_line (tag_id);

-- 5. Old gold taken in exchange. touch_percent is what the shop TESTED, not what the customer claims.
--    Valued on fine weight at the fine (24K) buy rate: a working assumption, see jeweller questions.
CREATE TABLE sales.invoice_old_gold (
    id            BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    invoice_id    BIGINT         NOT NULL REFERENCES sales.invoice(id) ON DELETE CASCADE,
    line_no       SMALLINT       NOT NULL CHECK (line_no > 0),
    description   VARCHAR(200)   NOT NULL,
    metal_type    VARCHAR(20)    NOT NULL CHECK (metal_type IN ('GOLD', 'SILVER', 'PLATINUM')),
    gross_wt      NUMERIC(12, 3) NOT NULL CHECK (gross_wt > 0),
    less_wt       NUMERIC(12, 3) NOT NULL DEFAULT 0 CHECK (less_wt >= 0), -- stones, dust, lac
    net_wt        NUMERIC(12, 3) NOT NULL CHECK (net_wt > 0),
    touch_percent NUMERIC(6, 3)  NOT NULL CHECK (touch_percent > 0 AND touch_percent <= 100),
    fine_wt       NUMERIC(12, 3) NOT NULL,
    daily_rate_id BIGINT         REFERENCES core.daily_rates(id),
    rate_per_gram NUMERIC(12, 4) NOT NULL CHECK (rate_per_gram > 0), -- per gram of fine metal
    amount        NUMERIC(14, 2) NOT NULL,
    created_at    TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
    created_by    VARCHAR(60)    REFERENCES core.users(id),
    updated_at    TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
    updated_by    VARCHAR(60)    REFERENCES core.users(id),
    row_version   INTEGER        NOT NULL DEFAULT 1,
    CONSTRAINT ck_old_gold_net    CHECK (net_wt = gross_wt - less_wt),
    CONSTRAINT ck_old_gold_fine   CHECK (fine_wt = round(net_wt * touch_percent / 100, 3)),
    CONSTRAINT ck_old_gold_amount CHECK (amount = round(fine_wt * rate_per_gram, 2)),
    UNIQUE (invoice_id, line_no)
);

-- 6. Payments: a bill can be split across modes. Advance and scheme redemption come with their own tables.
CREATE TABLE sales.invoice_payment (
    id          BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    invoice_id  BIGINT         NOT NULL REFERENCES sales.invoice(id) ON DELETE CASCADE,
    line_no     SMALLINT       NOT NULL CHECK (line_no > 0),
    mode        VARCHAR(10)    NOT NULL CHECK (mode IN ('CASH', 'CARD', 'UPI', 'BANK', 'CHEQUE')),
    amount      NUMERIC(14, 2) NOT NULL CHECK (amount > 0),
    reference   VARCHAR(60),   -- card approval code, UPI ref, cheque no
    created_at  TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
    created_by  VARCHAR(60)    REFERENCES core.users(id),
    updated_at  TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
    updated_by  VARCHAR(60)    REFERENCES core.users(id),
    row_version INTEGER        NOT NULL DEFAULT 1,
    -- UPI, bank and cheque payments are traced by their reference; cash and card may go without.
    CHECK (mode NOT IN ('UPI', 'BANK', 'CHEQUE') OR btrim(COALESCE(reference, '')) <> ''),
    UNIQUE (invoice_id, line_no)
);

CREATE INDEX idx_sales_invoice_payment_invoice ON sales.invoice_payment (invoice_id);
-- Cash per customer per day: section 186 counts one person's receipts in a day together, so the counter
-- looks up today's posted bills by phone (walk-ins) or party before taking cash.
CREATE INDEX idx_sales_invoice_phone_day ON sales.invoice (cust_phone, invoice_date) WHERE status = 'POSTED';

-- 7. The POST check, run at COMMIT (a deferred constraint trigger), so it sees the final lines and payments.
--    ORDER MATTERS in the POST service: the D6 line guard refuses any line under a POSTED header, so the
--    service writes lines, old gold and payments while the header is still DRAFT, and flips status to POSTED
--    as its LAST statement. BaseRepository's Delete -> Update -> Add batch would flip the header first.
CREATE OR REPLACE FUNCTION sales.check_posted_invoice()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
DECLARE
    h      sales.invoice%ROWTYPE;
    v_cnt  INTEGER;
    v_tax  NUMERIC; v_cgst NUMERIC; v_sgst NUMERIC; v_igst NUMERIC;
    v_old  NUMERIC; v_paid NUMERIC;
BEGIN
    -- Re-read: at COMMIT the row may have changed again since this trigger was queued.
    SELECT * INTO h FROM sales.invoice WHERE id = NEW.id;
    IF h.status <> 'POSTED' THEN
        RETURN NULL;
    END IF;

    SELECT count(*), COALESCE(sum(taxable_value), 0), COALESCE(sum(cgst_amount), 0),
           COALESCE(sum(sgst_amount), 0), COALESCE(sum(igst_amount), 0)
      INTO v_cnt, v_tax, v_cgst, v_sgst, v_igst
      FROM sales.invoice_line WHERE invoice_id = h.id;
    SELECT COALESCE(sum(amount), 0) INTO v_old  FROM sales.invoice_old_gold WHERE invoice_id = h.id;
    SELECT COALESCE(sum(amount), 0) INTO v_paid FROM sales.invoice_payment  WHERE invoice_id = h.id;

    IF v_cnt = 0 THEN
        RAISE EXCEPTION 'INVOICE_INCOMPLETE' USING ERRCODE = 'CFV02',
            DETAIL = format('invoice id %s is posted with no lines.', h.id);
    END IF;

    IF h.taxable_total <> v_tax OR h.cgst_total <> v_cgst OR h.sgst_total <> v_sgst OR h.igst_total <> v_igst
       OR h.old_gold_total <> v_old OR h.paid_total <> v_paid THEN
        RAISE EXCEPTION 'INVOICE_TOTALS_MISMATCH' USING ERRCODE = 'CFV01',
            DETAIL = format('invoice id %s: header %s/%s/%s/%s/%s/%s, lines %s/%s/%s/%s/%s/%s.', h.id,
                h.taxable_total, h.cgst_total, h.sgst_total, h.igst_total, h.old_gold_total, h.paid_total,
                v_tax, v_cgst, v_sgst, v_igst, v_old, v_paid);
    END IF;

    -- Proof of the claim (D16): each line's tag is SOLD, and a SALE movement of this invoice carries the
    -- same weights. Two bills can't both sell one tag, and a tag edited after the scan can't be priced
    -- from stale weights: the claim copies the tag's weights at claim time, the line must match them.
    IF EXISTS (
        SELECT 1
        FROM sales.invoice_line l
        JOIN inventory.tag t ON t.id = l.tag_id
        WHERE l.invoice_id = h.id
          AND (t.status <> 'SOLD' OR NOT EXISTS (
                SELECT 1 FROM inventory.stock_movement m
                WHERE m.tag_id = l.tag_id AND m.movement_type = 'SALE'
                  AND m.ref_doc_type = 'sales.invoice' AND m.ref_doc_id = h.id
                  AND m.gross_wt = l.gross_wt AND m.net_wt = l.net_wt AND m.fine_wt = l.fine_wt))) THEN
        RAISE EXCEPTION 'INVOICE_TAG_NOT_CLAIMED' USING ERRCODE = 'CFV03',
            DETAIL = format('invoice id %s: a line''s tag is not claimed by this invoice with these weights.', h.id);
    END IF;

    -- Overpaid never; underpaid (udhaar) only against a party, whose ledger carries the balance.
    IF h.paid_total > h.net_payable OR (h.paid_total < h.net_payable AND h.party_id IS NULL) THEN
        RAISE EXCEPTION 'INVOICE_INCOMPLETE' USING ERRCODE = 'CFV02',
            DETAIL = format('invoice id %s: net %s, paid %s, party %s.', h.id, h.net_payable, h.paid_total,
                COALESCE(h.party_id::text, 'none'));
    END IF;

    RETURN NULL;
END;
$$;

CREATE CONSTRAINT TRIGGER trg_invoice_post_check
    AFTER INSERT OR UPDATE OF status ON sales.invoice
    DEFERRABLE INITIALLY DEFERRED
    FOR EACH ROW WHEN (NEW.status = 'POSTED')
    EXECUTE FUNCTION sales.check_posted_invoice();

-- 8. D6: posted and void invoices are append-only, lines included.
CALL core.attach_posted_guard('sales.invoice');
CALL core.attach_posted_guard('sales.invoice_line',     'sales.invoice', 'invoice_id');
CALL core.attach_posted_guard('sales.invoice_old_gold', 'sales.invoice', 'invoice_id');
CALL core.attach_posted_guard('sales.invoice_payment',  'sales.invoice', 'invoice_id');

-- 9. Audit columns and row_version (D4) on the new tables.
CALL core.sync_audit_triggers();

-- 10. Change history (D15). Not on the counter (like tag_number_series).
CALL audit.attach_row_history('sales.invoice');
CALL audit.attach_row_history('sales.invoice_line');
CALL audit.attach_row_history('sales.invoice_old_gold');
CALL audit.attach_row_history('sales.invoice_payment');

-- 11. Name fix: 110's comment said 'sale.invoice'; the schema is 'sales'. Applied scripts are never edited,
--     so the corrected text lives in the catalog instead.
COMMENT ON COLUMN inventory.stock_movement.ref_doc_type IS
    'SALE: the document that claimed the tag, e.g. ''sales.invoice''.';
-- ============================================================================
-- Estimates (D19): a price given to a customer without selling.
--
-- An estimate is what was SHOWN: shop, customer, names, HUIDs, weights, rates, tax and totals are copied onto it. It is
-- never changed and never deleted; a changed offer is a new estimate. It claims no tag, takes no money (there is no
-- paid column on purpose) and holds no PAN. Its numbers have their own series: MAIN/E2627/000123.
--
-- What the database guarantees here:
--     1. append-only: caratflow_app has SELECT and INSERT only, and a trigger refuses UPDATE, DELETE and TRUNCATE for
--        every login (CFV08);
--     2. lines and old gold are written only by the transaction that writes their estimate (CFV09);
--     3. at COMMIT: at least one line, and header totals equal the sums (CFV10);
--     4. the same per-line maths as sales.invoice_line (112).
--
-- Not attached to the change history (D15): a row never changes, so the tables are their own history, like
-- inventory.stock_movement. No updated_* or row_version for the same reason.
--
-- Open or sold is NOT stored: it is worked out from the posted bills (EstimateStatus.cs), so it can't go stale.
--
-- Backward compatible (AGENTS.md): new tables, and one nullable column on sales.invoice the previous API never writes.
-- LIMIT (as in 103 / 109 / 110): the owner login can still DISABLE TRIGGER; caratflow_app can't (D17).
-- ============================================================================

-- 1. Number counters, as sales.invoice_number_series (112): taken inside the save's transaction, so a rollback gives the
--    number back. Never mixed with bill numbers: the E makes the two impossible to confuse.
CREATE TABLE sales.estimate_number_series (
    branch_id   BIGINT   NOT NULL REFERENCES core.branches(id),
    fiscal_year SMALLINT NOT NULL CHECK (fiscal_year BETWEEN 2020 AND 2100),
    last_no     INTEGER  NOT NULL CHECK (last_no BETWEEN 1 AND 999999),
    PRIMARY KEY (branch_id, fiscal_year)
);

-- 2. The estimate.
CREATE TABLE sales.estimate (
    id                 BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    branch_id          BIGINT         NOT NULL REFERENCES core.branches(id),
    estimate_no        VARCHAR(17)    NOT NULL UNIQUE CHECK (estimate_no ~ '^[A-Z]{1,4}/E[0-9]{4}/[0-9]{6}$'),
    fiscal_year        SMALLINT       NOT NULL,
    estimate_date      DATE           NOT NULL,
    -- The last day the price is meant for (core.system_settings 'estimate_valid_days', 0 to 30 days later).
    valid_until        DATE           NOT NULL,
    -- The shop as it was. No GSTIN or BIS number: an estimate is no tax document and must not look like one.
    seller_name        VARCHAR(150)   NOT NULL,
    seller_legal_name  VARCHAR(200),
    seller_address     TEXT           NOT NULL,
    seller_phone       VARCHAR(20),
    -- The customer as shown. Name, phone and address are the only personal data here (see the guard below).
    party_id           BIGINT         REFERENCES core.parties(id),
    cust_name          VARCHAR(200),
    cust_phone         VARCHAR(20),
    cust_address       TEXT,
    cust_state_code    VARCHAR(2)     NOT NULL CHECK (cust_state_code ~ '^[0-9]{2}$'),
    is_inter_state     BOOLEAN        NOT NULL,
    tax_rule_version   VARCHAR(20)    NOT NULL,
    taxable_total      NUMERIC(14, 2) NOT NULL CHECK (taxable_total >= 0),
    cgst_total         NUMERIC(14, 2) NOT NULL CHECK (cgst_total >= 0),
    sgst_total         NUMERIC(14, 2) NOT NULL CHECK (sgst_total >= 0),
    igst_total         NUMERIC(14, 2) NOT NULL CHECK (igst_total >= 0),
    invoice_total      NUMERIC(14, 2) NOT NULL,
    old_gold_total     NUMERIC(14, 2) NOT NULL CHECK (old_gold_total >= 0),
    round_off          NUMERIC(4, 2)  NOT NULL CHECK (round_off > -1 AND round_off < 1),
    net_payable        NUMERIC(14, 2) NOT NULL CHECK (net_payable >= 0),
    -- The held bill this estimate was made from, if any. NO FOREIGN KEY on purpose: deleting a held bill deletes its row
    -- for good (InvoiceService.DeleteDraftAsync). A key would refuse that delete, and ON DELETE SET NULL is an UPDATE of
    -- the estimate, which the guard refuses. Identity values are never reused, so an old id can't point at another bill.
    source_invoice_id  BIGINT,
    -- The counter's key for this estimate: a save repeated after a lost answer makes one estimate (as 114 for bills).
    save_key           UUID           NOT NULL,
    created_at         TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
    created_by         VARCHAR(60)    NOT NULL REFERENCES core.users(id)
                                      DEFAULT NULLIF(current_setting('app.current_user_id', true), ''),
    CONSTRAINT ck_estimate_valid CHECK (valid_until BETWEEN estimate_date AND estimate_date + 30),
    CONSTRAINT ck_estimate_total CHECK (invoice_total = taxable_total + cgst_total + sgst_total + igst_total),
    CONSTRAINT ck_estimate_tax_kind CHECK (
        CASE WHEN is_inter_state THEN cgst_total = 0 AND sgst_total = 0 ELSE igst_total = 0 END),
    CONSTRAINT ck_estimate_fiscal_year CHECK (fiscal_year = EXTRACT(YEAR FROM estimate_date - INTERVAL '3 months')),
    CONSTRAINT ck_estimate_no_year CHECK (
        substr(estimate_no, strpos(estimate_no, '/') + 2, 4)
            = lpad((fiscal_year % 100)::text, 2, '0') || lpad(((fiscal_year + 1) % 100)::text, 2, '0'))
);

CREATE UNIQUE INDEX ux_estimate_save_key ON sales.estimate (save_key);
CREATE INDEX idx_sales_estimate_branch_date ON sales.estimate (branch_id, estimate_date DESC, id DESC);
CREATE INDEX idx_sales_estimate_phone ON sales.estimate (cust_phone) WHERE cust_phone IS NOT NULL;

-- 3. Its pieces, with the names and HUIDs as shown.
CREATE TABLE sales.estimate_line (
    estimate_id     BIGINT         NOT NULL REFERENCES sales.estimate(id),
    line_no         SMALLINT       NOT NULL CHECK (line_no > 0),
    tag_id          BIGINT         NOT NULL REFERENCES inventory.tag(id),
    tag_row_version INTEGER        NOT NULL,
    tag_no          VARCHAR(20)    NOT NULL,
    item_name       VARCHAR(100)   NOT NULL,
    purity_id       BIGINT         NOT NULL REFERENCES core.metal_purities(id),
    purity_code     VARCHAR(20)    NOT NULL,
    purity_name     VARCHAR(60)    NOT NULL,
    huids           TEXT,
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
    stone_amount    NUMERIC(14, 2) NOT NULL CHECK (stone_amount >= 0),
    discount_amount NUMERIC(14, 2) NOT NULL CHECK (discount_amount >= 0),
    taxable_value   NUMERIC(14, 2) NOT NULL CHECK (taxable_value >= 0),
    tax_rule_id     BIGINT         NOT NULL REFERENCES core.tax_rules(id),
    cgst_percent    NUMERIC(5, 2)  NOT NULL CHECK (cgst_percent >= 0),
    sgst_percent    NUMERIC(5, 2)  NOT NULL CHECK (sgst_percent >= 0),
    igst_percent    NUMERIC(5, 2)  NOT NULL CHECK (igst_percent >= 0),
    cgst_amount     NUMERIC(14, 2) NOT NULL,
    sgst_amount     NUMERIC(14, 2) NOT NULL,
    igst_amount     NUMERIC(14, 2) NOT NULL,
    line_total      NUMERIC(14, 2) NOT NULL,
    PRIMARY KEY (estimate_id, line_no),
    UNIQUE (estimate_id, tag_id),
    -- The same rules as sales.invoice_line (112).
    CONSTRAINT ck_est_line_net   CHECK (net_wt = gross_wt - stone_wt),
    CONSTRAINT ck_est_line_fine  CHECK (fine_wt = round(net_wt * touch_percent / 100, 3)),
    CONSTRAINT ck_est_line_metal CHECK (metal_value = round(net_wt * rate_per_gram, 2)),
    CONSTRAINT ck_est_line_making_fixed CHECK (making_type <> 'FIXED' OR making_amount = making_value),
    CONSTRAINT ck_est_line_tax_kind CHECK (igst_percent = 0 OR (cgst_percent = 0 AND sgst_percent = 0)),
    CONSTRAINT ck_est_line_cgst CHECK (cgst_amount = round(taxable_value * cgst_percent / 100, 2)),
    CONSTRAINT ck_est_line_sgst CHECK (sgst_amount = round(taxable_value * sgst_percent / 100, 2)),
    CONSTRAINT ck_est_line_igst CHECK (igst_amount = round(taxable_value * igst_percent / 100, 2)),
    CONSTRAINT ck_est_line_total CHECK (line_total = taxable_value + cgst_amount + sgst_amount + igst_amount)
);

CREATE INDEX idx_sales_estimate_line_tag ON sales.estimate_line (tag_id);

-- 4. Old gold the customer would give. Nothing is taken: only its value is part of the price.
CREATE TABLE sales.estimate_old_gold (
    estimate_id   BIGINT         NOT NULL REFERENCES sales.estimate(id),
    line_no       SMALLINT       NOT NULL CHECK (line_no > 0),
    description   VARCHAR(200)   NOT NULL,
    metal_type    VARCHAR(20)    NOT NULL CHECK (metal_type IN ('GOLD', 'SILVER', 'PLATINUM')),
    gross_wt      NUMERIC(12, 3) NOT NULL CHECK (gross_wt > 0),
    less_wt       NUMERIC(12, 3) NOT NULL CHECK (less_wt >= 0),
    net_wt        NUMERIC(12, 3) NOT NULL CHECK (net_wt > 0),
    touch_percent NUMERIC(6, 3)  NOT NULL CHECK (touch_percent > 0 AND touch_percent <= 100),
    fine_wt       NUMERIC(12, 3) NOT NULL,
    daily_rate_id BIGINT         REFERENCES core.daily_rates(id),
    rate_per_gram NUMERIC(12, 4) NOT NULL CHECK (rate_per_gram > 0),
    amount        NUMERIC(14, 2) NOT NULL,
    PRIMARY KEY (estimate_id, line_no),
    CONSTRAINT ck_est_old_gold_net    CHECK (net_wt = gross_wt - less_wt),
    CONSTRAINT ck_est_old_gold_fine   CHECK (fine_wt = round(net_wt * touch_percent / 100, 3)),
    CONSTRAINT ck_est_old_gold_amount CHECK (amount = round(fine_wt * rate_per_gram, 2))
);

-- 5. Append-only, for every login.
--    v_blankable is EMPTY: today every UPDATE is refused. How long the name, phone and address of someone who did not
--    buy may be kept is an open legal question (D19). A later migration can allow exactly that and nothing else: replace
--    this function with v_blankable = '{cust_name,cust_phone,cust_address}' and GRANT UPDATE on those columns. The rest of
--    the function already makes sure that only listed columns change, and only to NULL.
CREATE OR REPLACE FUNCTION sales.guard_estimate()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
DECLARE
    v_blankable TEXT[] := '{}'::text[];
    v_old       JSONB;
    v_new       JSONB;
BEGIN
    IF TG_OP = 'UPDATE' AND TG_TABLE_NAME = 'estimate' AND cardinality(v_blankable) > 0 THEN
        v_old := to_jsonb(OLD);
        v_new := to_jsonb(NEW);
        IF (v_old - v_blankable) = (v_new - v_blankable)
           AND NOT EXISTS (SELECT 1 FROM unnest(v_blankable) c
                           WHERE v_new ->> c IS NOT NULL AND v_new -> c IS DISTINCT FROM v_old -> c) THEN
            RETURN NEW;
        END IF;
    END IF;
    RAISE EXCEPTION 'ESTIMATE_APPEND_ONLY' USING ERRCODE = 'CFV08',
        DETAIL = format('%s.%s is append-only: %s is not allowed.', TG_TABLE_SCHEMA, TG_TABLE_NAME, TG_OP);
END;
$$;

-- 6. Lines and old gold only in the transaction that wrote their estimate: a line added tomorrow would change what was
--    shown. xmin = the transaction that wrote the row (explained in 116, sales.refund_only_in_void); an estimate's row is
--    written once, so a later transaction always sees another xmin.
CREATE OR REPLACE FUNCTION sales.estimate_child_with_header()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
DECLARE
    v_xmin BIGINT;
BEGIN
    SELECT e.xmin::text::bigint INTO v_xmin FROM sales.estimate e WHERE e.id = NEW.estimate_id;
    IF v_xmin IS DISTINCT FROM pg_current_xact_id()::text::bigint % 4294967296 THEN
        RAISE EXCEPTION 'ESTIMATE_ALREADY_SAVED' USING ERRCODE = 'CFV09',
            DETAIL = format('estimate id %s: %s is written only by the transaction that creates the estimate.',
                            NEW.estimate_id, TG_TABLE_NAME);
    END IF;
    RETURN NEW;
END;
$$;

DO $$
DECLARE
    t TEXT;
BEGIN
    FOREACH t IN ARRAY ARRAY['estimate', 'estimate_line', 'estimate_old_gold'] LOOP
        EXECUTE format('CREATE TRIGGER trg_%1$s_append_only BEFORE UPDATE OR DELETE ON sales.%1$I
                        FOR EACH ROW EXECUTE FUNCTION sales.guard_estimate()', t);
        EXECUTE format('CREATE TRIGGER trg_%1$s_no_truncate BEFORE TRUNCATE ON sales.%1$I
                        FOR EACH STATEMENT EXECUTE FUNCTION sales.guard_estimate()', t);
        IF t <> 'estimate' THEN
            EXECUTE format('CREATE TRIGGER trg_%1$s_with_header BEFORE INSERT ON sales.%1$I
                            FOR EACH ROW EXECUTE FUNCTION sales.estimate_child_with_header()', t);
        END IF;
    END LOOP;
END $$;

-- 7. At COMMIT (a deferred constraint trigger, as 112): the estimate has lines and its totals are their sums. Step 6
--    makes this check final.
CREATE OR REPLACE FUNCTION sales.check_estimate()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
DECLARE
    v_cnt INTEGER;
    v_tax NUMERIC; v_cgst NUMERIC; v_sgst NUMERIC; v_igst NUMERIC; v_old NUMERIC;
BEGIN
    SELECT count(*), COALESCE(sum(taxable_value), 0), COALESCE(sum(cgst_amount), 0),
           COALESCE(sum(sgst_amount), 0), COALESCE(sum(igst_amount), 0)
      INTO v_cnt, v_tax, v_cgst, v_sgst, v_igst
      FROM sales.estimate_line WHERE estimate_id = NEW.id;
    SELECT COALESCE(sum(amount), 0) INTO v_old FROM sales.estimate_old_gold WHERE estimate_id = NEW.id;

    IF v_cnt = 0 OR NEW.taxable_total <> v_tax OR NEW.cgst_total <> v_cgst OR NEW.sgst_total <> v_sgst
       OR NEW.igst_total <> v_igst OR NEW.old_gold_total <> v_old THEN
        RAISE EXCEPTION 'ESTIMATE_INCOMPLETE' USING ERRCODE = 'CFV10',
            DETAIL = format('estimate id %s: %s lines; header %s/%s/%s/%s/%s, lines %s/%s/%s/%s/%s.', NEW.id, v_cnt,
                NEW.taxable_total, NEW.cgst_total, NEW.sgst_total, NEW.igst_total, NEW.old_gold_total,
                v_tax, v_cgst, v_sgst, v_igst, v_old);
    END IF;
    RETURN NULL;
END;
$$;

CREATE CONSTRAINT TRIGGER trg_estimate_check
    AFTER INSERT ON sales.estimate
    DEFERRABLE INITIALLY DEFERRED
    FOR EACH ROW EXECUTE FUNCTION sales.check_estimate();

-- 8. D17: the default privileges gave the app full DML; append-only tables take UPDATE and DELETE back here.
--    AppRoleCheck lists them as SELECT, INSERT, so a missing REVOKE stops the API at startup.
REVOKE UPDATE, DELETE ON sales.estimate, sales.estimate_line, sales.estimate_old_gold FROM caratflow_app;

-- 9. A bill remembers the estimate it was made from. Written by the insert only (InvoiceRepository); the D6 guard and
--    the change history (109) cover the column without being attached again. One estimate may lead to two bills (one
--    piece today, one next week), so the index is not unique.
ALTER TABLE sales.invoice ADD COLUMN estimate_id BIGINT REFERENCES sales.estimate(id);
CREATE INDEX idx_sales_invoice_estimate ON sales.invoice (estimate_id) WHERE estimate_id IS NOT NULL;

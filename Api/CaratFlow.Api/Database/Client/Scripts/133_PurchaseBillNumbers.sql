-- ============================================================================
-- Purchases (D27): bill 11/1 is not bill 1/11.
--
-- 132 compared a supplier's bill numbers by their letters and digits only, so book 1 bill 11 and book 11 bill 1 were both '111'
-- and the second paper was refused as "already entered". Now every run of other characters counts as one '-':
--     'A-12/26' = 'a 12 26' (still the same paper), '1/11' <> '11/1'.
-- 'A12/26' and 'A-12/26' are two numbers from now on: a separator that is missing can't be guessed.
--
-- PurchaseService.RefuseSecondAsync builds the same key to name the first bill; change both together.
-- Backward compatible (AGENTS.md): the same function and columns. The previous API version still refuses a second paper, it only
-- can't always say under which of our numbers the first one is stored.
-- ============================================================================

-- 1. The guard of 132 with the new key; nothing else in it changed. CREATE OR REPLACE keeps its trigger and its rights.
CREATE OR REPLACE FUNCTION purchase.guard_bill()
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
    -- Any run of other characters becomes one '-', never nothing: 1/11 and 11/1 are two papers.
    -- A number without a single letter or digit keeps its own characters.
    NEW.supplier_bill_key := COALESCE(NULLIF(btrim(regexp_replace(upper(NEW.supplier_bill_no), '[^[:alnum:]]+', '-', 'g'), '-'), ''), NEW.supplier_bill_no);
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

-- 2. Stored bills get the new key too, else a paper entered before today could be entered twice. The key is our own working value,
--    not something from the paper. The table is append-only, so its trigger is off for this one statement; DDL is transactional in
--    PostgreSQL: if anything fails, the trigger is back with the rollback.
ALTER TABLE purchase.bill DISABLE TRIGGER trg_bill_append_only;
UPDATE purchase.bill
SET supplier_bill_key = COALESCE(NULLIF(btrim(regexp_replace(upper(supplier_bill_no), '[^[:alnum:]]+', '-', 'g'), '-'), ''), supplier_bill_no);
ALTER TABLE purchase.bill ENABLE TRIGGER trg_bill_append_only;

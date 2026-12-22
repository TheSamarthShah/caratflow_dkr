-- ============================================================================
-- What a printed tax invoice needs, stored on the bill (D18 "Seller snapshot").
--
-- GST rule 46 wants the supplier's name, address and GSTIN on the invoice. A posted bill must keep showing the
-- shop as it was when the bill was posted: a branch renamed or moved later must not change it (D6). So posting
-- copies the branch's details onto the header, and each line's category name, purity name and HUIDs onto the
-- line, the same way the customer is already copied.
--
-- posted_at / posted_by: who posted the bill and when. updated_by is moved by every later write (a void, one day),
-- invoice_date has no time and row_version names nobody.
--
-- Backward compatible (AGENTS.md): every column is nullable and no check makes one required, so the previous API
-- version, which never writes them, still runs. Bills posted before this script keep NULL: the D6 guard compares
-- every column except the void ones (to_jsonb(row) - void columns), so it already refuses a backfill, and the change
-- history (109) records every column that is not skipped. Neither needs to be attached again.
-- ============================================================================

-- 1. The branch: the name as on the GST registration (name stays the short display name) and the PIN code.
--    gstin, bis_license_no, phone, address, city and invoice_prefix exist already.
ALTER TABLE core.branches
    ADD COLUMN legal_name VARCHAR(200),
    ADD COLUMN pincode    VARCHAR(6) CHECK (pincode ~ '^[1-9][0-9]{5}$');

-- 2. The seller as it was at POST. A DRAFT keeps all of these NULL.
ALTER TABLE sales.invoice
    ADD COLUMN seller_name       VARCHAR(150),
    ADD COLUMN seller_legal_name VARCHAR(200),
    ADD COLUMN seller_address    TEXT,          -- address, city and PIN code as printed
    ADD COLUMN seller_phone      VARCHAR(20),
    ADD COLUMN seller_state_code VARCHAR(2),
    ADD COLUMN seller_gstin      VARCHAR(15),
    ADD COLUMN seller_bis_no     VARCHAR(30),
    ADD COLUMN posted_at         TIMESTAMPTZ,
    ADD COLUMN posted_by         VARCHAR(60) REFERENCES core.users(id);

-- 3. Each line's names as they were at POST.
ALTER TABLE sales.invoice_line
    ADD COLUMN item_name   VARCHAR(100),  -- inventory.item_category.name
    ADD COLUMN purity_name VARCHAR(60),   -- core.metal_purities.name
    ADD COLUMN huids       TEXT;          -- 'ABC123, DEF456', as the stock list shows them

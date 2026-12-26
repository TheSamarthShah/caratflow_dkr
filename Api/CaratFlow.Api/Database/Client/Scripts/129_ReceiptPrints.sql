-- ============================================================================
-- Udhaar, three gaps closed (D24; 122, 127 and 128 are reserved for old gold, purchases and credit notes).
--
--     ledger.receipt_print      each time a receipt's print was opened, as sales.invoice_print (115). Copy 1 is the original,
--                               later ones say "Reprint, copy N" on the paper: an old receipt printed again can't pass as the
--                               receipt for new money.
--     account_entry.cash_part   how much of an opening ADVANCE the shop took in cash. It counts for section 186 with the bill
--                               that uses the advance. 0 on every stored row, as they counted until now.
--
-- The database gives the copy number, the user and the time itself: nobody, not even with the app's login, can write a
-- second "copy 1" or a print in another user's name.
--
-- Backward compatible (AGENTS.md): a new table, and a new column with a default. The previous API version prints without
-- counting and enters advances with no cash part.
-- ============================================================================

-- 1. Prints. Their rows are their own history: no audit columns, no row history.
CREATE TABLE ledger.receipt_print (
    receipt_id  BIGINT       NOT NULL REFERENCES ledger.receipt(id),
    copy_no     INT          NOT NULL CHECK (copy_no >= 1),
    printed_at  TIMESTAMPTZ  NOT NULL,
    printed_by  VARCHAR(60)  NOT NULL REFERENCES core.users(id),
    PRIMARY KEY (receipt_id, copy_no)
);

CREATE OR REPLACE FUNCTION ledger.number_receipt_print()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
BEGIN
    NEW.printed_by := NULLIF(current_setting('app.current_user_id', true), '');
    NEW.printed_at := clock_timestamp();
    IF NOT EXISTS (SELECT 1 FROM core.users u
                   WHERE u.id = NEW.printed_by AND u.is_active AND u.role IN ('OWNER', 'ADMIN', 'MANAGER', 'CASHIER')) THEN
        RAISE EXCEPTION 'ACCOUNT_ROLE_NOT_ALLOWED' USING ERRCODE = 'CFL02', DETAIL = 'print of a receipt.';
    END IF;
    -- The customer's row, the lock every writer of an account takes: two counters printing one receipt queue here, and the
    -- next statement sees the copy the first one committed. (Not the receipt's own row: locking it needs UPDATE, which
    -- caratflow_app does not have on an append-only table.)
    PERFORM 1 FROM core.parties p WHERE p.id = (SELECT r.party_id FROM ledger.receipt r WHERE r.id = NEW.receipt_id) FOR NO KEY UPDATE;
    SELECT COALESCE(max(copy_no), 0) + 1 INTO NEW.copy_no FROM ledger.receipt_print WHERE receipt_id = NEW.receipt_id;
    RETURN NEW;
END;
$$;

CREATE TRIGGER trg_receipt_print_number BEFORE INSERT ON ledger.receipt_print
    FOR EACH ROW EXECUTE FUNCTION ledger.number_receipt_print();
CREATE TRIGGER trg_receipt_print_append_only BEFORE UPDATE OR DELETE ON ledger.receipt_print
    FOR EACH ROW EXECUTE FUNCTION ledger.append_only();
CREATE TRIGGER trg_receipt_print_no_truncate BEFORE TRUNCATE ON ledger.receipt_print
    FOR EACH STATEMENT EXECUTE FUNCTION ledger.append_only();

-- D17: the default privileges (111) gave the app full DML; an append-only table takes UPDATE and DELETE back.
REVOKE UPDATE, DELETE ON ledger.receipt_print FROM caratflow_app;
REVOKE EXECUTE ON FUNCTION ledger.number_receipt_print() FROM PUBLIC;

-- 2. The cash in an opening advance. Only there: a receipt says its mode itself, and a debt was never money.
ALTER TABLE ledger.account_entry ADD COLUMN cash_part NUMERIC(14, 2) NOT NULL DEFAULT 0;
ALTER TABLE ledger.account_entry ADD CONSTRAINT ck_account_entry_cash_part CHECK (
    cash_part = 0 OR (kind = 'OPENING' AND corrects_id IS NULL AND cash_part > 0 AND cash_part <= -amount));

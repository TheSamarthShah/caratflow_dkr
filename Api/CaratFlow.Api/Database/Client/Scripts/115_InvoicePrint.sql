-- ============================================================================
-- Printing a posted bill (D18 "Printing").
--
-- A posted bill can't change (D6), so its copy count can't be a column on it. Each print the browser OPENS adds one row
-- here; copy 1 is the original, later copies are reprints. The browser can't tell whether paper came out, so a row
-- means "print opened", not "printed" (a cancelled dialog or a lost answer still counts).
--
-- Append-only, twice over (as inventory.stock_movement, migration 110):
--   * caratflow_app has SELECT and INSERT only (the REVOKE below; the default privileges of 111 gave it UPDATE, DELETE);
--   * a trigger refuses UPDATE, DELETE and TRUNCATE for every login, the owner included (CFV04).
-- Its rows are their own history: no audit columns, no row history.
--
-- No branch_id: a print belongs to its bill, which has one, and only the bill's own branch may print it (D2).
-- No id: (invoice_id, copy_no) is the key, so no sequence either.
--
-- The API takes the next copy_no under the bill row's FOR UPDATE lock (InvoicePrintService): two counters printing the
-- same bill queue there and get copies 1 and 2. The primary key is the backstop if anything ever skips the lock.
--
-- Backward compatible (AGENTS.md): a new table the previous API version never touches.
-- ============================================================================

CREATE TABLE sales.invoice_print (
    invoice_id  BIGINT       NOT NULL REFERENCES sales.invoice(id),
    copy_no     INT          NOT NULL CHECK (copy_no >= 1),
    printed_at  TIMESTAMPTZ  NOT NULL DEFAULT NOW(),
    printed_by  VARCHAR(60)  NOT NULL REFERENCES core.users(id),
    PRIMARY KEY (invoice_id, copy_no)
);

CREATE OR REPLACE FUNCTION sales.guard_invoice_print()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'INVOICE_PRINT_APPEND_ONLY' USING ERRCODE = 'CFV04',
        DETAIL = format('%s.%s is append-only: %s is not allowed.', TG_TABLE_SCHEMA, TG_TABLE_NAME, TG_OP);
END;
$$;

CREATE TRIGGER trg_invoice_print_append_only
    BEFORE UPDATE OR DELETE ON sales.invoice_print
    FOR EACH ROW EXECUTE FUNCTION sales.guard_invoice_print();
CREATE TRIGGER trg_invoice_print_no_truncate
    BEFORE TRUNCATE ON sales.invoice_print
    FOR EACH STATEMENT EXECUTE FUNCTION sales.guard_invoice_print();

-- D17: the default privileges gave the app full DML; an append-only table takes UPDATE and DELETE back here.
-- AppRoleCheck lists it as SELECT, INSERT, so a missing REVOKE stops the API at startup.
REVOKE UPDATE, DELETE ON sales.invoice_print FROM caratflow_app;

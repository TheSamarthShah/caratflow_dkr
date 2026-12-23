-- ============================================================================
-- Voiding a posted sales bill (D6, D18 "Void").
--
-- A wrong bill stays, marked VOID with who, when and why. Its pieces go back to stock, and the money handed back is
-- recorded. The invoice number stays used. No edit and no undo of a void.
--
-- What this script adds:
--     1. the D6 guard reads the roles allowed to void from a trigger argument; only sales.invoice gets one;
--     2. sales.invoice.void_old_gold_returned: the cashier confirmed that the old gold went back to the customer;
--     3. sales.invoice_refund: append-only, and a row only in the transaction that voids its bill;
--     4. stock movement type SALE_VOID (the piece comes back);
--     5. inventory.guard_tag: SOLD -> IN_STOCK only for a tag whose latest sale is a VOID bill;
--     6. a check at COMMIT: a VOID bill has refunds equal to what was paid, and each piece's return movement;
--     7. the cash index also covers VOID bills (section 186 counts their cash, see InvoiceRepository.CashTakenAsync);
--     8. change history (D15) on the refunds, and the indexes the posted bills list needs.
--
-- Errors (class 'CF', mapped by PostgresErrorMap):
--     CFP04 VOID_ROLE_NOT_ALLOWED       403  a void by a role the trigger argument does not list (sales.invoice)
--     CFV05 INVOICE_REFUND_APPEND_ONLY  409  UPDATE, DELETE or TRUNCATE on sales.invoice_refund
--     CFV06 INVOICE_REFUND_NOT_IN_VOID  409  a refund row outside the transaction that voids its bill
--     CFV07 INVOICE_VOID_INCOMPLETE     422  at COMMIT: refunds differ from paid_total, a piece not returned, old gold
--                                            not confirmed
--
-- Backward compatible (AGENTS.md): new table, new nullable column, replaced function bodies that refuse only what no
-- earlier API version does (it never voids a sales bill: InvoiceRepository is not a DocumentRepository), a wider CHECK,
-- and an index that serves the old query too (step 7).
-- LIMIT (as in 103 / 109 / 110): the owner login can still DISABLE TRIGGER; caratflow_app can't (D17).
-- ============================================================================

-- 1. The D6 header guard (103), with the roles allowed to void taken from the trigger's argument.
--    No argument: OWNER only, exactly as before. Every other document table keeps its argument-less trigger.
--
--    SAFE FALLBACK: core.attach_posted_guard('sales.invoice') run again re-creates the trigger WITHOUT the argument, so
--    voids of sales bills fall back to owner-only. Wider roles come only from the CREATE TRIGGER at the end of this step.
CREATE OR REPLACE FUNCTION core.guard_posted_document()
RETURNS TRIGGER AS $$
DECLARE
    v_user_id VARCHAR(60) := NULLIF(current_setting('app.current_user_id', true), '');
    -- TG_ARGV holds text; '{OWNER,ADMIN}'::text[] turns the argument into an array.
    v_roles   TEXT[] := CASE WHEN TG_NARGS > 0 THEN TG_ARGV[0]::text[] ELSE ARRAY['OWNER'] END;
    -- Columns a void may change. Audit columns are listed because trg_auto_audit fires first
    -- (BEFORE triggers run in name order) and has already moved them. void_old_gold_returned exists only on
    -- sales.invoice; removing a missing key from a jsonb changes nothing on the other tables.
    v_void_columns TEXT[] := ARRAY['status', 'void_reason', 'voided_at', 'voided_by', 'void_old_gold_returned',
                                   'updated_at', 'updated_by', 'row_version'];
BEGIN
    IF TG_OP = 'DELETE' THEN
        IF OLD.status IN ('POSTED', 'VOID') THEN
            RAISE EXCEPTION 'DOCUMENT_POSTED' USING ERRCODE = 'CFP01',
                DETAIL = format('%s id %s is %s and cannot be deleted.', TG_TABLE_NAME, OLD.id, OLD.status);
        END IF;
        RETURN OLD;
    END IF;

    -- UPDATE
    IF OLD.status = 'VOID' THEN
        RAISE EXCEPTION 'DOCUMENT_POSTED' USING ERRCODE = 'CFP01',
            DETAIL = format('%s id %s is void and cannot change.', TG_TABLE_NAME, OLD.id);
    END IF;

    IF OLD.status = 'POSTED' THEN
        -- The only allowed change to a posted row is the void itself.
        IF NEW.status IS DISTINCT FROM 'VOID'
           OR (to_jsonb(OLD) - v_void_columns) IS DISTINCT FROM (to_jsonb(NEW) - v_void_columns) THEN
            RAISE EXCEPTION 'DOCUMENT_POSTED' USING ERRCODE = 'CFP01',
                DETAIL = format('%s id %s is posted: only a void is allowed.', TG_TABLE_NAME, OLD.id);
        END IF;

        IF btrim(COALESCE(NEW.void_reason, '')) = '' THEN
            RAISE EXCEPTION 'VOID_REASON_REQUIRED' USING ERRCODE = 'CFP02';
        END IF;

        -- The database still checks an active user with an allowed role, whatever the API decided.
        IF v_user_id IS NULL OR NOT EXISTS (
            SELECT 1 FROM core.users u
            WHERE u.id = v_user_id AND u.role = ANY(v_roles) AND u.is_active
        ) THEN
            IF TG_NARGS > 0 THEN
                RAISE EXCEPTION 'VOID_ROLE_NOT_ALLOWED' USING ERRCODE = 'CFP04';
            END IF;
            RAISE EXCEPTION 'VOID_OWNER_ONLY' USING ERRCODE = 'CFP03';
        END IF;

        -- Who and when come from the session, never from the statement.
        NEW.voided_at := NOW();
        NEW.voided_by := v_user_id;
    END IF;

    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

DROP TRIGGER IF EXISTS trg_posted_guard ON sales.invoice;
-- sales.void (C#, RolePermissions) may be narrower than this list; the database is the outer limit. AUDITOR never.
CREATE TRIGGER trg_posted_guard BEFORE UPDATE OR DELETE ON sales.invoice
    FOR EACH ROW EXECUTE FUNCTION core.guard_posted_document('{OWNER,ADMIN,MANAGER,CASHIER}');

-- 2. The old gold the customer gave is handed back with a void: the cashier confirms it, and the bill keeps that.
--    NULL on every bill that is not void (and on POSTED ones: the guard lets only a void set it).
ALTER TABLE sales.invoice ADD COLUMN void_old_gold_returned BOOLEAN;

-- 3. Money handed back when a bill is voided. One row per mode, like the payments; refunds must add up to paid_total
--    exactly (step 6). refunded_on is the Indian calendar day the money went back (the API's clock, read once):
--    the posted bills list counts refunds on that day, and the payments on the bill's own date.
--    Append-only, like inventory.stock_movement: caratflow_app has SELECT and INSERT only (the REVOKE below), and a
--    trigger refuses UPDATE, DELETE and TRUNCATE for every login. No updated_* or row_version: rows never change, so
--    the audit trigger is not attached; created_by comes from the session (D3).
CREATE TABLE sales.invoice_refund (
    invoice_id   BIGINT         NOT NULL REFERENCES sales.invoice(id),
    line_no      SMALLINT       NOT NULL CHECK (line_no > 0),
    mode         VARCHAR(10)    NOT NULL CHECK (mode IN ('CASH', 'CARD', 'UPI', 'BANK', 'CHEQUE')),
    amount       NUMERIC(14, 2) NOT NULL CHECK (amount > 0),
    reference    VARCHAR(60),   -- the refund's own UTR / cheque no, never the customer's payment reference
    refunded_on  DATE           NOT NULL,
    created_at   TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
    created_by   VARCHAR(60)    NOT NULL REFERENCES core.users(id)
                                DEFAULT NULLIF(current_setting('app.current_user_id', true), ''),
    -- The same rule as sales.invoice_payment.
    CHECK (mode NOT IN ('UPI', 'BANK', 'CHEQUE') OR btrim(COALESCE(reference, '')) <> ''),
    PRIMARY KEY (invoice_id, line_no)
);

CREATE INDEX idx_sales_invoice_refund_day ON sales.invoice_refund (refunded_on);

CREATE OR REPLACE FUNCTION sales.guard_invoice_refund()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'INVOICE_REFUND_APPEND_ONLY' USING ERRCODE = 'CFV05',
        DETAIL = format('%s.%s is append-only: %s is not allowed.', TG_TABLE_SCHEMA, TG_TABLE_NAME, TG_OP);
END;
$$;

CREATE TRIGGER trg_invoice_refund_append_only
    BEFORE UPDATE OR DELETE ON sales.invoice_refund
    FOR EACH ROW EXECUTE FUNCTION sales.guard_invoice_refund();
CREATE TRIGGER trg_invoice_refund_no_truncate
    BEFORE TRUNCATE ON sales.invoice_refund
    FOR EACH STATEMENT EXECUTE FUNCTION sales.guard_invoice_refund();

-- A refund row only in the transaction that voids its bill: the bill must be VOID, and its row must have been written
-- by THIS transaction. xmin is the id of the transaction that wrote the row version; pg_current_xact_id() is ours as
-- a 64-bit number (epoch in the high bits), and xmin holds its low 32 bits. A VOID row never changes again (D6), so a
-- later transaction always sees an older xmin: a second refund added afterwards is refused, as is one under a POSTED
-- or DRAFT bill. A row lock (print's FOR UPDATE) sets xmax, not xmin, so it can't make a later transaction look like
-- the voiding one.
CREATE OR REPLACE FUNCTION sales.refund_only_in_void()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
DECLARE
    v_status TEXT;
    v_xmin   BIGINT;
BEGIN
    SELECT i.status, i.xmin::text::bigint INTO v_status, v_xmin FROM sales.invoice i WHERE i.id = NEW.invoice_id;
    IF v_status IS DISTINCT FROM 'VOID' OR v_xmin <> pg_current_xact_id()::text::bigint % 4294967296 THEN
        RAISE EXCEPTION 'INVOICE_REFUND_NOT_IN_VOID' USING ERRCODE = 'CFV06',
            DETAIL = format('invoice id %s is %s: a refund is written only by the transaction that voids it.',
                            NEW.invoice_id, COALESCE(v_status, 'missing'));
    END IF;
    RETURN NEW;
END;
$$;

CREATE TRIGGER trg_invoice_refund_in_void
    BEFORE INSERT ON sales.invoice_refund
    FOR EACH ROW EXECUTE FUNCTION sales.refund_only_in_void();

-- D17: the default privileges gave the app full DML; an append-only table takes UPDATE and DELETE back here.
-- AppRoleCheck lists it as SELECT, INSERT, so a missing REVOKE stops the API at startup.
REVOKE UPDATE, DELETE ON sales.invoice_refund FROM caratflow_app;

-- 4. SALE_VOID: a voided bill's piece comes back to stock. The tag's weights, the bill it came back from, the branch
--    it is in. Postgres named 110's inline CHECK <table>_<column>_check.
ALTER TABLE inventory.stock_movement DROP CONSTRAINT stock_movement_movement_type_check;
ALTER TABLE inventory.stock_movement ADD CONSTRAINT ck_stock_movement_type
    CHECK (movement_type IN ('ENTRY', 'ADJUST', 'TRANSFER', 'REMOVE', 'SALE', 'SALE_VOID'));
ALTER TABLE inventory.stock_movement ADD CONSTRAINT ck_stock_movement_sale_void
    CHECK (movement_type <> 'SALE_VOID'
           OR (ref_doc_type IS NOT NULL AND ref_doc_id IS NOT NULL AND to_branch_id IS NOT NULL));
COMMENT ON COLUMN inventory.stock_movement.ref_doc_type IS
    'SALE: the document that claimed the tag; SALE_VOID: the voided document it came back from. E.g. ''sales.invoice''.';

-- 5. A SOLD or REMOVED tag is final, with ONE exception: SOLD -> IN_STOCK when the tag's LATEST sale belongs to a
--    sales invoice that is VOID. Only the status (and the audit columns trg_auto_audit moved) may change then.
--    "Latest" matters: a piece returned by a void and sold again on a new bill has the new bill as its latest sale, so
--    the old void can never take it back. REMOVED stays final.
CREATE OR REPLACE FUNCTION inventory.guard_tag()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
DECLARE
    v_status_only TEXT[] := ARRAY['status', 'updated_at', 'updated_by', 'row_version'];
BEGIN
    IF TG_OP = 'DELETE' THEN
        RAISE EXCEPTION 'TAG_NOT_EDITABLE' USING ERRCODE = 'CFS01',
            DETAIL = format('tag %s cannot be deleted.', OLD.tag_no);
    END IF;
    IF OLD.status = 'SOLD' AND NEW.status = 'IN_STOCK'
       AND (to_jsonb(OLD) - v_status_only) = (to_jsonb(NEW) - v_status_only)
       AND EXISTS (
            SELECT 1 FROM sales.invoice i
            WHERE i.status = 'VOID'
              AND i.id = (SELECT m.ref_doc_id FROM inventory.stock_movement m
                          WHERE m.tag_id = OLD.id AND m.movement_type = 'SALE' AND m.ref_doc_type = 'sales.invoice'
                          ORDER BY m.id DESC LIMIT 1)) THEN
        RETURN NEW;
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

-- 6. The void check, run at COMMIT (a deferred constraint trigger), so it sees the refunds and the returned pieces.
--    Refund rows can only be written in this same transaction (step 3), so the check here is final.
CREATE OR REPLACE FUNCTION sales.check_void_invoice()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
DECLARE
    h          sales.invoice%ROWTYPE;
    v_refunded NUMERIC;
BEGIN
    SELECT * INTO h FROM sales.invoice WHERE id = NEW.id;
    IF h.status <> 'VOID' THEN
        RETURN NULL;
    END IF;

    SELECT COALESCE(sum(amount), 0) INTO v_refunded FROM sales.invoice_refund WHERE invoice_id = h.id;
    IF v_refunded <> h.paid_total THEN
        RAISE EXCEPTION 'INVOICE_VOID_INCOMPLETE' USING ERRCODE = 'CFV07',
            DETAIL = format('invoice id %s: paid %s, refunded %s.', h.id, h.paid_total, v_refunded);
    END IF;

    IF h.old_gold_total > 0 AND h.void_old_gold_returned IS NOT TRUE THEN
        RAISE EXCEPTION 'INVOICE_VOID_INCOMPLETE' USING ERRCODE = 'CFV07',
            DETAIL = format('invoice id %s: old gold of %s was not confirmed as handed back.', h.id, h.old_gold_total);
    END IF;

    IF EXISTS (
        SELECT 1
        FROM sales.invoice_line l
        JOIN inventory.tag t ON t.id = l.tag_id
        WHERE l.invoice_id = h.id
          AND (t.status <> 'IN_STOCK' OR NOT EXISTS (
                SELECT 1 FROM inventory.stock_movement m
                WHERE m.tag_id = l.tag_id AND m.movement_type = 'SALE_VOID'
                  AND m.ref_doc_type = 'sales.invoice' AND m.ref_doc_id = h.id))) THEN
        RAISE EXCEPTION 'INVOICE_VOID_INCOMPLETE' USING ERRCODE = 'CFV07',
            DETAIL = format('invoice id %s: a piece is not back in stock with its return movement.', h.id);
    END IF;

    RETURN NULL;
END;
$$;

CREATE CONSTRAINT TRIGGER trg_invoice_void_check
    AFTER UPDATE OF status ON sales.invoice
    DEFERRABLE INITIALLY DEFERRED
    FOR EACH ROW WHEN (NEW.status = 'VOID')
    EXECUTE FUNCTION sales.check_void_invoice();

-- 7. Cash per person per day now counts VOID bills too (their cash was received; the refund is subtracted on its own).
--    The wider partial index also serves the previous API's `status = 'POSTED'` query (PostgreSQL proves POSTED is in
--    the list), so the narrow one is dropped: two would only slow down writes.
DROP INDEX sales.idx_sales_invoice_phone_day;
CREATE INDEX idx_sales_invoice_phone_day ON sales.invoice (cust_phone, invoice_date) WHERE status IN ('POSTED', 'VOID');

-- 8. The posted bills list filters voids by the time of the void.
CREATE INDEX idx_sales_invoice_voided ON sales.invoice (branch_id, voided_at) WHERE status = 'VOID';

-- 9. Change history (D15). The void itself is recorded by sales.invoice's history (109/112) and the tags' by
--    inventory.tag's. The refunds are append-only, so they would be their own history (like stock_movement); they are
--    attached anyway, so the owner sees them in the same report as the void.
CALL audit.attach_row_history('sales.invoice_refund');

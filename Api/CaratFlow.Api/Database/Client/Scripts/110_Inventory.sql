-- ============================================================================
-- Stock that billing sells from: item categories, stone types, tags (one physical piece each) with their
-- stones and HUIDs, tag numbering and the append-only stock movement ledger.
-- No GST, no purchase bill, no labels here.
--
-- The server (TagService) computes every weight and refuses client values that differ. The CHECKs and
-- triggers below make the same rules hold for raw SQL, so the database never stores a tag whose weights
-- don't add up (D5: round each line, then sum; half away from zero, which is what round(numeric) does).
--
-- Errors from our own triggers (class 'CF', mapped by PostgresErrorMap):
--     CFS01 TAG_NOT_EDITABLE           409  a SOLD / REMOVED tag (or its stones / HUIDs) changed; any tag deleted
--     CFS02 STOCK_MOVEMENT_APPEND_ONLY 409  UPDATE, DELETE or TRUNCATE on inventory.stock_movement
--     CFS03 PURITY_IN_USE              409  touch_percent / metal_type of a purity a tag uses
--     CFS04 CATEGORY_IN_USE            409  metal_type of a category a tag uses
--     CFS05 TAG_STONE_TOTAL_MISMATCH   422  tag.stone_wt is not the sum of its stone lines (checked at commit)
--
-- Backward compatible: only new tables, plus a trigger on core.metal_purities that refuses a change no
-- earlier API version makes (it has no purity screen).
-- LIMIT (as in 103 / 109): the table owner can still DISABLE TRIGGER.
-- ============================================================================

-- 1. Item categories (ring, chain, ...): client-wide master (D12: never deleted, is_active).
CREATE TABLE inventory.item_category (
    id                   BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    code                 VARCHAR(20)    NOT NULL UNIQUE,
    name                 VARCHAR(100)   NOT NULL,
    metal_type           VARCHAR(20)    NOT NULL CHECK (metal_type IN ('GOLD', 'SILVER', 'PLATINUM')),
    -- Letters only: 'R' + 100001 can never be read as 'R1' + 00001.
    tag_prefix           VARCHAR(6)     NOT NULL CHECK (tag_prefix ~ '^[A-Z]{1,6}$'),
    default_making_type  VARCHAR(10)    CHECK (default_making_type IN ('PER_GRAM', 'PERCENT', 'FIXED')),
    default_making_value NUMERIC(14, 4) CHECK (default_making_value >= 0),
    is_active            BOOLEAN        NOT NULL DEFAULT TRUE,
    created_at           TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
    created_by           VARCHAR(60)    REFERENCES core.users(id),
    updated_at           TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
    updated_by           VARCHAR(60)    REFERENCES core.users(id),
    discontinued_at      TIMESTAMPTZ,
    discontinued_by      VARCHAR(60)    REFERENCES core.users(id),
    row_version          INTEGER        NOT NULL DEFAULT 1,
    CHECK ((default_making_type IS NULL) = (default_making_value IS NULL))
);

-- 2. Stone types (diamond, ruby, CZ, ...).
CREATE TABLE inventory.stone_type (
    id              BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    code            VARCHAR(20)    NOT NULL UNIQUE,
    name            VARCHAR(100)   NOT NULL,
    default_unit    VARCHAR(2)     NOT NULL DEFAULT 'CT' CHECK (default_unit IN ('CT', 'G')),
    default_rate    NUMERIC(12, 4) CHECK (default_rate >= 0), -- per default_unit
    is_active       BOOLEAN        NOT NULL DEFAULT TRUE,
    created_at      TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
    created_by      VARCHAR(60)    REFERENCES core.users(id),
    updated_at      TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
    updated_by      VARCHAR(60)    REFERENCES core.users(id),
    discontinued_at TIMESTAMPTZ,
    discontinued_by VARCHAR(60)    REFERENCES core.users(id),
    row_version     INTEGER        NOT NULL DEFAULT 1
);

-- 3. Tag number counters, one row per prefix. Taken with INSERT .. ON CONFLICT DO UPDATE .. RETURNING inside
--    the tag's own transaction: the row lock serializes two counters, and a rollback also rolls back the
--    increment. A counter, not business data: no audit columns, no history.
CREATE TABLE inventory.tag_number_series (
    prefix  VARCHAR(6) PRIMARY KEY CHECK (prefix ~ '^[A-Z]{1,6}$'),
    last_no BIGINT     NOT NULL CHECK (last_no > 0)
);

-- 4. Tags: one physical piece. Branch-owned (D2). Never deleted.
CREATE TABLE inventory.tag (
    id             BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    tag_no         VARCHAR(20)    NOT NULL UNIQUE,
    branch_id      BIGINT         NOT NULL REFERENCES core.branches(id),
    category_id    BIGINT         NOT NULL REFERENCES inventory.item_category(id),
    purity_id      BIGINT         NOT NULL REFERENCES core.metal_purities(id),
    touch_percent  NUMERIC(6, 3)  NOT NULL CHECK (touch_percent > 0 AND touch_percent <= 100), -- copied from the purity
    gross_wt       NUMERIC(12, 3) NOT NULL CHECK (gross_wt > 0),
    stone_wt       NUMERIC(12, 3) NOT NULL DEFAULT 0 CHECK (stone_wt >= 0),
    net_wt         NUMERIC(12, 3) NOT NULL CHECK (net_wt > 0),
    fine_wt        NUMERIC(12, 3) NOT NULL,
    making_type    VARCHAR(10)    NOT NULL CHECK (making_type IN ('PER_GRAM', 'PERCENT', 'FIXED')),
    making_value   NUMERIC(14, 4) NOT NULL CHECK (making_value >= 0),
    supplier_id    BIGINT         REFERENCES core.parties(id),
    cost_amount    NUMERIC(14, 2) CHECK (cost_amount >= 0),
    status         VARCHAR(10)    NOT NULL DEFAULT 'IN_STOCK' CHECK (status IN ('IN_STOCK', 'SOLD', 'REMOVED')),
    received_on    DATE           NOT NULL,
    removed_reason VARCHAR(200),
    remarks        VARCHAR(500),
    created_at     TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
    created_by     VARCHAR(60)    REFERENCES core.users(id),
    updated_at     TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
    updated_by     VARCHAR(60)    REFERENCES core.users(id),
    row_version    INTEGER        NOT NULL DEFAULT 1,
    -- The weight math, enforced here as well as in TagWeights (C#). Netting is exact; fine is rounded once.
    CONSTRAINT ck_tag_net  CHECK (net_wt = gross_wt - stone_wt),
    CONSTRAINT ck_tag_fine CHECK (fine_wt = round(net_wt * touch_percent / 100, 3)),
    -- Making: a per-gram value is a rate (4 decimals), a percent at most 100 (3 decimals), a fixed one money (2).
    CONSTRAINT ck_tag_making CHECK (CASE making_type
        WHEN 'PERCENT' THEN making_value <= 100 AND making_value = round(making_value, 3)
        WHEN 'FIXED'   THEN making_value = round(making_value, 2)
        ELSE TRUE END),
    CONSTRAINT ck_tag_removed CHECK (status <> 'REMOVED' OR btrim(COALESCE(removed_reason, '')) <> '')
);

CREATE INDEX idx_inventory_tag_branch_status ON inventory.tag (branch_id, status, purity_id);
CREATE INDEX idx_inventory_tag_purity        ON inventory.tag (purity_id);
CREATE INDEX idx_inventory_tag_category      ON inventory.tag (category_id);

-- 5. Stones of a tag. weight is in weight_unit; weight_g is the line's weight in grams, rounded per line.
CREATE TABLE inventory.tag_stone (
    id            BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    tag_id        BIGINT         NOT NULL REFERENCES inventory.tag(id),
    line_no       SMALLINT       NOT NULL CHECK (line_no > 0),
    stone_type_id BIGINT         NOT NULL REFERENCES inventory.stone_type(id),
    pieces        INTEGER        NOT NULL CHECK (pieces > 0),
    weight        NUMERIC(12, 3) NOT NULL CHECK (weight > 0),
    weight_unit   VARCHAR(2)     NOT NULL CHECK (weight_unit IN ('CT', 'G')),
    weight_g      NUMERIC(12, 3) NOT NULL,
    rate          NUMERIC(12, 4) CHECK (rate >= 0), -- per weight_unit
    amount        NUMERIC(14, 2) NOT NULL DEFAULT 0 CHECK (amount >= 0),
    created_at    TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
    created_by    VARCHAR(60)    REFERENCES core.users(id),
    updated_at    TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
    updated_by    VARCHAR(60)    REFERENCES core.users(id),
    row_version   INTEGER        NOT NULL DEFAULT 1,
    -- 1 carat = 0.2 g exactly. A 3-decimal carat value times 0.2 ends in an even 4th decimal, so this
    -- rounding never meets an exact tie.
    CONSTRAINT ck_tag_stone_grams CHECK (weight_g = CASE weight_unit WHEN 'CT' THEN round(weight * 0.2, 3) ELSE weight END),
    CONSTRAINT ck_tag_stone_amount CHECK (rate IS NULL OR amount = round(weight * rate, 2)),
    UNIQUE (tag_id, line_no)
);

-- 6. HUIDs of a tag: zero or more (a set or a pair can carry several). in_stock mirrors the tag's status
--    (kept by triggers) so a partial unique index can stop one HUID on two IN_STOCK tags, race-free.
CREATE TABLE inventory.tag_huid (
    id          BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    tag_id      BIGINT       NOT NULL REFERENCES inventory.tag(id),
    huid        VARCHAR(6)   NOT NULL CHECK (huid ~ '^[A-Z0-9]{6}$'),
    in_stock    BOOLEAN      NOT NULL DEFAULT TRUE,
    created_at  TIMESTAMPTZ  NOT NULL DEFAULT NOW(),
    created_by  VARCHAR(60)  REFERENCES core.users(id),
    updated_at  TIMESTAMPTZ  NOT NULL DEFAULT NOW(),
    updated_by  VARCHAR(60)  REFERENCES core.users(id),
    row_version INTEGER      NOT NULL DEFAULT 1
);

CREATE INDEX idx_inventory_tag_huid_tag ON inventory.tag_huid (tag_id);
CREATE UNIQUE INDEX ux_tag_huid_in_stock ON inventory.tag_huid (huid) WHERE in_stock;

-- 7. Stock movements: append-only ledger. Every entry, weight correction, transfer, removal and sale
--    writes one row in the same transaction as the tag change. Its rows are their own history (no
--    audit.row_change): created_by comes from the session context (D3).
CREATE TABLE inventory.stock_movement (
    id             BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    tag_id         BIGINT         NOT NULL REFERENCES inventory.tag(id),
    movement_type  VARCHAR(10)    NOT NULL CHECK (movement_type IN ('ENTRY', 'ADJUST', 'TRANSFER', 'REMOVE', 'SALE')),
    from_branch_id BIGINT         REFERENCES core.branches(id), -- NULL for ENTRY
    to_branch_id   BIGINT         REFERENCES core.branches(id), -- NULL for REMOVE / SALE
    -- ENTRY / TRANSFER / REMOVE / SALE: the tag's weights at that moment. ADJUST: new minus old.
    gross_wt       NUMERIC(12, 3) NOT NULL,
    net_wt         NUMERIC(12, 3) NOT NULL,
    fine_wt        NUMERIC(12, 3) NOT NULL,
    reason         VARCHAR(200),
    ref_doc_type   VARCHAR(40),   -- SALE: the document that claimed the tag (e.g. 'sale.invoice')
    ref_doc_id     BIGINT,
    created_at     TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
    created_by     VARCHAR(60)    REFERENCES core.users(id)
                                  DEFAULT NULLIF(current_setting('app.current_user_id', true), ''),
    CHECK (movement_type <> 'REMOVE' OR btrim(COALESCE(reason, '')) <> ''),
    CHECK (movement_type <> 'SALE' OR (ref_doc_type IS NOT NULL AND ref_doc_id IS NOT NULL))
);

CREATE INDEX idx_inventory_movement_tag  ON inventory.stock_movement (tag_id, id);
CREATE INDEX idx_inventory_movement_time ON inventory.stock_movement (created_at DESC);

CREATE OR REPLACE FUNCTION inventory.guard_stock_movement()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'STOCK_MOVEMENT_APPEND_ONLY' USING ERRCODE = 'CFS02',
        DETAIL = format('%s.%s is append-only: %s is not allowed.', TG_TABLE_SCHEMA, TG_TABLE_NAME, TG_OP);
END;
$$;

CREATE TRIGGER trg_stock_movement_append_only
    BEFORE UPDATE OR DELETE ON inventory.stock_movement
    FOR EACH ROW EXECUTE FUNCTION inventory.guard_stock_movement();
CREATE TRIGGER trg_stock_movement_no_truncate
    BEFORE TRUNCATE ON inventory.stock_movement
    FOR EACH STATEMENT EXECUTE FUNCTION inventory.guard_stock_movement();

-- 8. A SOLD or REMOVED tag is final: no edit, and no tag is ever deleted. The only changes are
--    IN_STOCK -> anything. (Billing's void will add SOLD -> IN_STOCK with its own migration.)
CREATE OR REPLACE FUNCTION inventory.guard_tag()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'DELETE' THEN
        RAISE EXCEPTION 'TAG_NOT_EDITABLE' USING ERRCODE = 'CFS01',
            DETAIL = format('tag %s cannot be deleted.', OLD.tag_no);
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

CREATE TRIGGER trg_tag_guard
    BEFORE UPDATE OR DELETE ON inventory.tag
    FOR EACH ROW EXECUTE FUNCTION inventory.guard_tag();

-- Stones and HUIDs follow their tag. The one change allowed on a closed tag's HUID is the in_stock flag
-- (set by trg_tag_huid_status below when the tag is sold or removed).
CREATE OR REPLACE FUNCTION inventory.guard_tag_child()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
DECLARE
    v_tag_id BIGINT;
    v_status TEXT;
    v_flag_only TEXT[] := ARRAY['in_stock', 'updated_at', 'updated_by', 'row_version'];
BEGIN
    IF TG_OP = 'INSERT' THEN v_tag_id := NEW.tag_id; ELSE v_tag_id := OLD.tag_id; END IF;
    SELECT status INTO v_status FROM inventory.tag WHERE id = v_tag_id;
    IF v_status = 'IN_STOCK' THEN
        RETURN CASE WHEN TG_OP = 'DELETE' THEN OLD ELSE NEW END;
    END IF;
    IF TG_OP = 'UPDATE' AND TG_TABLE_NAME = 'tag_huid'
       AND (to_jsonb(OLD) - v_flag_only) = (to_jsonb(NEW) - v_flag_only) THEN
        RETURN NEW;
    END IF;
    RAISE EXCEPTION 'TAG_NOT_EDITABLE' USING ERRCODE = 'CFS01',
        DETAIL = format('%s of tag id %s: the tag is %s.', TG_TABLE_NAME, v_tag_id, v_status);
END;
$$;

CREATE TRIGGER trg_tag_stone_guard
    BEFORE INSERT OR UPDATE OR DELETE ON inventory.tag_stone
    FOR EACH ROW EXECUTE FUNCTION inventory.guard_tag_child();
CREATE TRIGGER trg_tag_huid_guard
    BEFORE INSERT OR UPDATE OR DELETE ON inventory.tag_huid
    FOR EACH ROW EXECUTE FUNCTION inventory.guard_tag_child();

-- in_stock always comes from the tag, whatever the insert said.
CREATE OR REPLACE FUNCTION inventory.tag_huid_in_stock()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
BEGIN
    NEW.in_stock := (SELECT t.status = 'IN_STOCK' FROM inventory.tag t WHERE t.id = NEW.tag_id);
    RETURN NEW;
END;
$$;

CREATE TRIGGER trg_tag_huid_in_stock
    BEFORE INSERT OR UPDATE OF tag_id, huid ON inventory.tag_huid
    FOR EACH ROW EXECUTE FUNCTION inventory.tag_huid_in_stock();

CREATE OR REPLACE FUNCTION inventory.tag_status_to_huids()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
BEGIN
    UPDATE inventory.tag_huid SET in_stock = (NEW.status = 'IN_STOCK')
    WHERE tag_id = NEW.id AND in_stock IS DISTINCT FROM (NEW.status = 'IN_STOCK');
    RETURN NULL;
END;
$$;

CREATE TRIGGER trg_tag_huid_status
    AFTER UPDATE OF status ON inventory.tag
    FOR EACH ROW WHEN (OLD.status IS DISTINCT FROM NEW.status)
    EXECUTE FUNCTION inventory.tag_status_to_huids();

-- 9. stone_wt = sum of the stone lines' weight_g. Checked at COMMIT (a deferred constraint trigger), because
--    the tag and its lines are written by separate statements of one save.
CREATE OR REPLACE FUNCTION inventory.check_tag_stone_total()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
DECLARE
    v_tag_id BIGINT;
    v_stored NUMERIC;
    v_lines  NUMERIC;
BEGIN
    -- IF, not one CASE: PL/pgSQL plans a whole expression, and inventory.tag has no tag_id field.
    IF TG_TABLE_NAME = 'tag' THEN
        v_tag_id := NEW.id;
    ELSIF TG_OP = 'DELETE' THEN
        v_tag_id := OLD.tag_id;
    ELSE
        v_tag_id := NEW.tag_id;
    END IF;
    SELECT stone_wt INTO v_stored FROM inventory.tag WHERE id = v_tag_id;
    SELECT COALESCE(sum(weight_g), 0) INTO v_lines FROM inventory.tag_stone WHERE tag_id = v_tag_id;
    IF v_stored IS NOT NULL AND v_stored <> v_lines THEN
        RAISE EXCEPTION 'TAG_STONE_TOTAL_MISMATCH' USING ERRCODE = 'CFS05',
            DETAIL = format('tag id %s: stone_wt %s, lines %s.', v_tag_id, v_stored, v_lines);
    END IF;
    RETURN NULL;
END;
$$;

CREATE CONSTRAINT TRIGGER trg_tag_stone_total
    AFTER INSERT OR UPDATE OF stone_wt ON inventory.tag
    DEFERRABLE INITIALLY DEFERRED
    FOR EACH ROW EXECUTE FUNCTION inventory.check_tag_stone_total();
CREATE CONSTRAINT TRIGGER trg_tag_stone_lines_total
    AFTER INSERT OR UPDATE OR DELETE ON inventory.tag_stone
    DEFERRABLE INITIALLY DEFERRED
    FOR EACH ROW EXECUTE FUNCTION inventory.check_tag_stone_total();

-- 10. A purity's touch and metal, and a category's metal, are locked once a tag uses them: changing the touch
--     would make every stored fine weight disagree with its purity. Each tag also keeps its own touch_percent.
CREATE OR REPLACE FUNCTION inventory.guard_purity_in_use()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
BEGIN
    IF (NEW.touch_percent IS DISTINCT FROM OLD.touch_percent OR NEW.metal_type IS DISTINCT FROM OLD.metal_type)
       AND EXISTS (SELECT 1 FROM inventory.tag WHERE purity_id = OLD.id) THEN
        RAISE EXCEPTION 'PURITY_IN_USE' USING ERRCODE = 'CFS03',
            DETAIL = format('purity %s is used by tags: touch and metal are locked.', OLD.code);
    END IF;
    RETURN NEW;
END;
$$;

CREATE TRIGGER trg_purity_in_use
    BEFORE UPDATE OF touch_percent, metal_type ON core.metal_purities
    FOR EACH ROW EXECUTE FUNCTION inventory.guard_purity_in_use();

CREATE OR REPLACE FUNCTION inventory.guard_category_in_use()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
BEGIN
    IF NEW.metal_type IS DISTINCT FROM OLD.metal_type
       AND EXISTS (SELECT 1 FROM inventory.tag WHERE category_id = OLD.id) THEN
        RAISE EXCEPTION 'CATEGORY_IN_USE' USING ERRCODE = 'CFS04',
            DETAIL = format('category %s is used by tags: its metal is locked.', OLD.code);
    END IF;
    RETURN NEW;
END;
$$;

CREATE TRIGGER trg_category_in_use
    BEFORE UPDATE OF metal_type ON inventory.item_category
    FOR EACH ROW EXECUTE FUNCTION inventory.guard_category_in_use();

-- 11. Audit trigger (created/updated/row_version) on the new tables that have the columns.
CALL core.sync_audit_triggers();

-- 12. Change history (D15) on every new table except the counter and stock_movement (its own history).
CALL audit.attach_row_history('inventory.item_category');
CALL audit.attach_row_history('inventory.stone_type');
CALL audit.attach_row_history('inventory.tag');
CALL audit.attach_row_history('inventory.tag_stone');
-- in_stock only mirrors the tag's status, which the tag's own history already shows.
CALL audit.attach_row_history('inventory.tag_huid', p_skip => ARRAY['in_stock']);

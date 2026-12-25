-- ============================================================================
-- Day summary (D23): every evening the owner gets the day in a few lines, on a page and ready to be sent.
--
--     summary.branch_start   the first day a branch has summaries for: written once, when the worker first sees the branch.
--                            Nothing dated before it is ever counted, not even as "late".
--     summary.day_summary    one row per branch and day: numbers and codes (JSON), no sentences, no customer data.
--     summary.day_item       which bills, voids, closings, stock counts and estimates that summary counted. A document is in
--                            ONE summary only (primary key), so "late" = dated an earlier day and in no summary yet. No clock
--                            is compared, so nothing falls between two summaries and nothing is counted twice.
--     summary.message        the outbox: the text of one summary on its way to the owner. Only its state moves.
--     summary.message_event  every try and how it ended.
--     summary.setting        per branch: the time, the discount limit, sending on or off, the owner's phone.
--
-- What the database guarantees (for every login):
--     1. branch_start, day_summary, day_item, message_event: never updated, deleted or truncated (CFD01);
--     2. days without a gap: the first summary is for starts_on, each next one for the day after the last (CFD02);
--     3. items only in the transaction that writes their summary (CFD03);
--     4. a message never changes its text, and an ended one (SENT, GIVEN_UP, UNKNOWN) never changes at all (CFD04);
--     5. settings are written by an active OWNER only, and sending needs a phone number (CFD05, CFD06);
--     6. the system actor's row in core.users never changes and is never active: nobody can sign in with it (CFD07).
--
-- Backward compatible (AGENTS.md): a new schema, new tables, and a trigger on core.users that only looks at role SYSTEM, which
-- no earlier version writes. LIMIT (as in 103 / 109 / 116 / 120): the owner login can DISABLE TRIGGER; caratflow_app can't.
-- ============================================================================

-- 1. The schema and its rights (D17). The backup login's global default privileges (117) already cover it.
CREATE SCHEMA summary;
GRANT USAGE ON SCHEMA summary TO caratflow_app;
ALTER DEFAULT PRIVILEGES IN SCHEMA summary GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO caratflow_app;
ALTER DEFAULT PRIVILEGES IN SCHEMA summary GRANT USAGE, SELECT ON SEQUENCES TO caratflow_app;

-- 2. The system actor. The row itself comes from the client seed 003 (it needs a branch, and a new database gets its first
--    branch from the seeds). Its id holds capitals and a colon, which no login name may (UserService.LoginPattern), so a
--    person can never have it; it has no login in the control database; and it is never active, which sign-in, refresh and
--    every request check.
CREATE OR REPLACE FUNCTION core.guard_system_user()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP <> 'INSERT' AND OLD.role = 'SYSTEM' THEN
        RAISE EXCEPTION 'SYSTEM_USER_FIXED' USING ERRCODE = 'CFD07', DETAIL = format('%s is a system actor: %s is not allowed.', OLD.id, TG_OP);
    END IF;
    IF TG_OP <> 'DELETE' AND NEW.role = 'SYSTEM' AND (TG_OP = 'UPDATE' OR NEW.is_active) THEN
        RAISE EXCEPTION 'SYSTEM_USER_FIXED' USING ERRCODE = 'CFD07', DETAIL = format('%s: a system actor is created inactive, never made from a user.', NEW.id);
    END IF;
    RETURN CASE TG_OP WHEN 'DELETE' THEN OLD ELSE NEW END;
END;
$$;
CREATE TRIGGER trg_users_system_guard BEFORE INSERT OR UPDATE OR DELETE ON core.users
    FOR EACH ROW EXECUTE FUNCTION core.guard_system_user();

-- 3. The start day.
CREATE TABLE summary.branch_start (
    branch_id  BIGINT      PRIMARY KEY REFERENCES core.branches(id),
    starts_on  DATE        NOT NULL,                       -- Indian day, from the API
    created_at TIMESTAMPTZ NOT NULL DEFAULT clock_timestamp(),
    created_by VARCHAR(60) NOT NULL REFERENCES core.users(id)
                           DEFAULT NULLIF(current_setting('app.current_user_id', true), '')
);

-- 4. The summaries. UNIQUE (branch_id, business_day) is also the index of "which day was the last one?", asked every 30 seconds.
CREATE TABLE summary.day_summary (
    id              BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    branch_id       BIGINT      NOT NULL REFERENCES core.branches(id),
    business_day    DATE        NOT NULL,
    -- CLOSED: the day was closed. TIME: nobody had closed it by the shop's time. LATER: written after the day was over.
    written_because VARCHAR(10) NOT NULL CHECK (written_because IN ('CLOSED', 'TIME', 'LATER')),
    written_at      TIMESTAMPTZ NOT NULL,                  -- the API's clock: "up to 21:14"
    content_version SMALLINT    NOT NULL CHECK (content_version > 0),
    content         JSONB       NOT NULL CHECK (jsonb_typeof(content) = 'object'),
    created_at      TIMESTAMPTZ NOT NULL DEFAULT clock_timestamp(),
    created_by      VARCHAR(60) NOT NULL REFERENCES core.users(id)
                                DEFAULT NULLIF(current_setting('app.current_user_id', true), ''),
    CONSTRAINT ux_day_summary_day UNIQUE (branch_id, business_day)
);

-- 5. What each summary counted. The primary key answers "is this document in a summary?".
CREATE TABLE summary.day_item (
    kind       VARCHAR(10) NOT NULL CHECK (kind IN ('BILL', 'VOID', 'CLOSING', 'COUNT', 'ESTIMATE')),
    ref_id     BIGINT      NOT NULL,                       -- id of the bill, closing, stock count or estimate
    summary_id BIGINT      NOT NULL REFERENCES summary.day_summary(id),
    late       BOOLEAN     NOT NULL,                       -- dated a day before the summary's own
    PRIMARY KEY (kind, ref_id)
);

-- 6. The outbox.
CREATE TABLE summary.message (
    id            BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    summary_id    BIGINT        NOT NULL UNIQUE REFERENCES summary.day_summary(id),
    branch_id     BIGINT        NOT NULL REFERENCES core.branches(id),
    message_key   UUID          NOT NULL UNIQUE,           -- the sender's key: the same message is recognised after a crash
    body          VARCHAR(1024) NOT NULL CHECK (body <> ''), -- WhatsApp's longest template body
    status        VARCHAR(10)   NOT NULL DEFAULT 'WAITING' CHECK (status IN ('WAITING', 'SENDING', 'SENT', 'GIVEN_UP', 'UNKNOWN')),
    tries         INTEGER       NOT NULL DEFAULT 0 CHECK (tries >= 0),
    next_try_at   TIMESTAMPTZ   NOT NULL,                  -- WAITING: when to try; SENDING: when the claim has run out
    give_up_at    TIMESTAMPTZ   NOT NULL,
    last_error    VARCHAR(60),                             -- a code, never the sender's text: that could name the phone
    ended_at      TIMESTAMPTZ,
    created_at    TIMESTAMPTZ   NOT NULL,
    CONSTRAINT ck_message_ended CHECK ((ended_at IS NOT NULL) = (status IN ('SENT', 'GIVEN_UP', 'UNKNOWN')))
);
-- The only rows the sender ever looks for: a handful, however old the shop is.
CREATE INDEX idx_summary_message_open ON summary.message (next_try_at) WHERE status IN ('WAITING', 'SENDING');

CREATE TABLE summary.message_event (
    id         BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    message_id BIGINT      NOT NULL REFERENCES summary.message(id),
    try_no     INTEGER     NOT NULL,
    event      VARCHAR(10) NOT NULL CHECK (event IN ('STARTED', 'SENT', 'FAILED', 'GIVEN_UP', 'UNKNOWN')),
    error      VARCHAR(60),
    at         TIMESTAMPTZ NOT NULL
);
CREATE INDEX idx_summary_message_event ON summary.message_event (message_id, id);

-- 7. Settings. No row: 22:30, 2000 rupees, sending off.
CREATE TABLE summary.setting (
    branch_id      BIGINT         PRIMARY KEY REFERENCES core.branches(id),
    send_at        TIME           NOT NULL CHECK (send_at BETWEEN TIME '12:00' AND TIME '23:55'), -- Indian time
    discount_limit NUMERIC(14, 2) NOT NULL CHECK (discount_limit >= 0),
    send_on        BOOLEAN        NOT NULL DEFAULT FALSE,
    owner_phone    VARCHAR(20),                            -- +91 and 10 digits; checked by the API and the guard, never by a CHECK:
                                                           -- PostgreSQL writes the whole row of a failed CHECK to its log
    created_at     TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
    created_by     VARCHAR(60)    REFERENCES core.users(id),
    updated_at     TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
    updated_by     VARCHAR(60)    REFERENCES core.users(id),
    row_version    INTEGER        NOT NULL DEFAULT 1
);
-- core.sync_audit_triggers() doesn't know this schema: attached by hand (users, times, row_version).
CREATE TRIGGER trg_auto_audit BEFORE INSERT OR UPDATE ON summary.setting
    FOR EACH ROW EXECUTE FUNCTION core.apply_basic_audit();

-- 8. Append-only, for every login.
CREATE OR REPLACE FUNCTION summary.append_only()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'SUMMARY_APPEND_ONLY' USING ERRCODE = 'CFD01',
        DETAIL = format('%s.%s: %s is not allowed.', TG_TABLE_SCHEMA, TG_TABLE_NAME, TG_OP);
END;
$$;

DO $$
DECLARE
    t TEXT;
BEGIN
    FOREACH t IN ARRAY ARRAY['branch_start', 'day_summary', 'day_item', 'message_event'] LOOP
        EXECUTE format('CREATE TRIGGER trg_%1$s_append_only BEFORE UPDATE OR DELETE ON summary.%1$I
                        FOR EACH ROW EXECUTE FUNCTION summary.append_only()', t);
    END LOOP;
    FOREACH t IN ARRAY ARRAY['branch_start', 'day_summary', 'day_item', 'message_event', 'message'] LOOP
        EXECUTE format('CREATE TRIGGER trg_%1$s_no_truncate BEFORE TRUNCATE ON summary.%1$I
                        FOR EACH STATEMENT EXECUTE FUNCTION summary.append_only()', t);
    END LOOP;
END $$;

-- 9. Days in order, none left out: "late" relies on the summary before.
CREATE OR REPLACE FUNCTION summary.guard_day()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
DECLARE
    v_next DATE;
BEGIN
    SELECT COALESCE((SELECT max(d.business_day) + 1 FROM summary.day_summary d WHERE d.branch_id = NEW.branch_id),
                    (SELECT s.starts_on FROM summary.branch_start s WHERE s.branch_id = NEW.branch_id)) INTO v_next;
    IF v_next IS NULL OR NEW.business_day <> v_next THEN
        -- The same day twice is left to the unique constraint: the API reads that as "the other instance was first".
        IF NOT EXISTS (SELECT 1 FROM summary.day_summary d WHERE d.branch_id = NEW.branch_id AND d.business_day = NEW.business_day) THEN
            RAISE EXCEPTION 'SUMMARY_DAY_ORDER' USING ERRCODE = 'CFD02',
                DETAIL = format('branch %s: the next summary is for %s, not %s.', NEW.branch_id, v_next, NEW.business_day);
        END IF;
    END IF;
    RETURN NEW;
END;
$$;
CREATE TRIGGER trg_day_summary_order BEFORE INSERT ON summary.day_summary
    FOR EACH ROW EXECUTE FUNCTION summary.guard_day();

-- 10. Items belong to the transaction that writes their summary (xmin explained in 116). One check per statement (as in 119).
CREATE OR REPLACE FUNCTION summary.items_with_summary()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
BEGIN
    IF EXISTS (SELECT 1 FROM (SELECT DISTINCT summary_id FROM added) a JOIN summary.day_summary d ON d.id = a.summary_id
               WHERE d.xmin::text::bigint <> pg_current_xact_id()::text::bigint % 4294967296) THEN
        RAISE EXCEPTION 'SUMMARY_ITEMS_LATE' USING ERRCODE = 'CFD03';
    END IF;
    RETURN NULL;
END;
$$;
CREATE TRIGGER trg_day_item_with_summary AFTER INSERT ON summary.day_item
    REFERENCING NEW TABLE AS added FOR EACH STATEMENT EXECUTE FUNCTION summary.items_with_summary();

-- 11. A message: only its state moves, and only forward.
CREATE OR REPLACE FUNCTION summary.guard_message()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
DECLARE
    v_moves TEXT[] := ARRAY['status', 'tries', 'next_try_at', 'last_error', 'ended_at'];
BEGIN
    IF TG_OP = 'UPDATE'
       AND (to_jsonb(OLD) - v_moves) = (to_jsonb(NEW) - v_moves)
       AND NEW.tries >= OLD.tries
       AND ((OLD.status = 'WAITING' AND NEW.status IN ('SENDING', 'GIVEN_UP'))
         OR (OLD.status = 'SENDING' AND NEW.status IN ('WAITING', 'SENT', 'GIVEN_UP', 'UNKNOWN'))) THEN
        RETURN NEW;
    END IF;
    RAISE EXCEPTION 'SUMMARY_MESSAGE_FINAL' USING ERRCODE = 'CFD04',
        DETAIL = format('message %s is %s: %s is not allowed.', OLD.id, OLD.status, TG_OP);
END;
$$;
CREATE TRIGGER trg_message_guard BEFORE UPDATE OR DELETE ON summary.message
    FOR EACH ROW EXECUTE FUNCTION summary.guard_message();

-- 12. Settings: an active OWNER. The messages never hold the number.
CREATE OR REPLACE FUNCTION summary.guard_setting()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM core.users u WHERE u.id = NULLIF(current_setting('app.current_user_id', true), '')
                                                AND u.is_active AND upper(btrim(u.role)) = 'OWNER') THEN
        RAISE EXCEPTION 'SUMMARY_SETTINGS_OWNER_ONLY' USING ERRCODE = 'CFD05';
    END IF;
    IF (NEW.send_on AND NEW.owner_phone IS NULL) OR NEW.owner_phone !~ '^\+91[6-9][0-9]{9}$' THEN
        RAISE EXCEPTION 'SUMMARY_PHONE_INVALID' USING ERRCODE = 'CFD06';
    END IF;
    RETURN NEW;
END;
$$;
CREATE TRIGGER trg_setting_guard BEFORE INSERT OR UPDATE ON summary.setting
    FOR EACH ROW EXECUTE FUNCTION summary.guard_setting();

-- 13. D17: AppRoleCheck lists the same rights, so a missing REVOKE stops the API at startup.
REVOKE UPDATE, DELETE ON summary.branch_start, summary.day_summary, summary.day_item, summary.message_event FROM caratflow_app;
REVOKE DELETE ON summary.message, summary.setting FROM caratflow_app;
REVOKE EXECUTE ON ALL ROUTINES IN SCHEMA summary FROM PUBLIC;
REVOKE EXECUTE ON FUNCTION core.guard_system_user() FROM PUBLIC;

-- 14. Change history (D15): the settings, with the phone only as "changed". The other tables are their own history.
CALL audit.attach_row_history('summary.setting', p_hidden => ARRAY['owner_phone']);

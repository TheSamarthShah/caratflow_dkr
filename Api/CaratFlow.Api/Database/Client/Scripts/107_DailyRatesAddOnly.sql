-- ============================================================================
-- D12: daily rates are add-only. A wrong rate is corrected by entering a newer one, so the rate a bill
-- was made with stays in the history as it was. RateService refuses changes first (clean 422 for the UI);
-- this guard makes the rule hold for raw SQL too, the same way 103 guards posted documents.
--
--     CFA01 RATE_ADD_ONLY   409   UPDATE, DELETE or TRUNCATE on an add-only table
--
-- Backward compatible: no earlier API version updates or deletes daily rates.
-- LIMIT (as in 103): the table owner can still DISABLE TRIGGER.
-- ============================================================================

CREATE OR REPLACE FUNCTION core.guard_add_only()
RETURNS TRIGGER AS $$
BEGIN
    RAISE EXCEPTION 'RATE_ADD_ONLY' USING ERRCODE = 'CFA01',
        DETAIL = format('%s.%s is add-only: %s is not allowed.', TG_TABLE_SCHEMA, TG_TABLE_NAME, TG_OP);
END;
$$ LANGUAGE plpgsql;

DROP TRIGGER IF EXISTS trg_add_only_rows ON core.daily_rates;
CREATE TRIGGER trg_add_only_rows
    BEFORE UPDATE OR DELETE ON core.daily_rates
    FOR EACH ROW EXECUTE FUNCTION core.guard_add_only();

-- TRUNCATE skips row triggers, so it gets its own statement trigger.
DROP TRIGGER IF EXISTS trg_add_only_truncate ON core.daily_rates;
CREATE TRIGGER trg_add_only_truncate
    BEFORE TRUNCATE ON core.daily_rates
    FOR EACH STATEMENT EXECUTE FUNCTION core.guard_add_only();


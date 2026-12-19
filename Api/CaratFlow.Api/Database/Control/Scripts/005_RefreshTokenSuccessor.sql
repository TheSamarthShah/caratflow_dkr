-- ============================================================================
-- Lost refresh responses (S2). The server rotated A to B but the browser never got B, so it sends A
-- again. Inside the grace window, while B has never been used, the API now issues a new cookie C
-- next to B ("sibling": both live until one of them is used). It needs to know A's replacement:
-- replaced_by_id. Once any live token of a session is used, every other live one is marked replaced
-- and falls under the normal reuse rule.
--
-- Nullable column only: the previous API version ignores it and keeps working on this schema.
-- ============================================================================

ALTER TABLE control.refresh_token
    ADD COLUMN replaced_by_id BIGINT REFERENCES control.refresh_token(id) ON DELETE SET NULL;

COMMENT ON COLUMN control.refresh_token.replaced_by_id IS
    'The token minted when this one was rotated. Its replaced_at IS NULL = the replacement was never used.';
COMMENT ON TABLE control.refresh_token IS
    'Hashes of a session''s refresh tokens. Live = replaced_at NULL: normally one, a few during a grace window.';

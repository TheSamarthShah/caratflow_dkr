-- ============================================================================
-- Access tokens issued before a password change or reset stop working (S2, the "security stamp"
-- pattern). Revoking refresh sessions alone leaves an already issued access token valid for up to
-- 30 minutes. The API already re-reads core.users (role, is_active) at most every 30 s for every
-- signed-in request; it now also refuses a token whose iat is before this column.
--
-- Nullable, no default: NULL = no cut-off. The previous API version ignores the column.
-- Written by the API's password change/reset and the CLI `user reset-password`.
-- ============================================================================

ALTER TABLE core.users ADD COLUMN tokens_valid_after TIMESTAMPTZ;

COMMENT ON COLUMN core.users.tokens_valid_after IS
    'Access tokens issued before this instant are refused (set by a password change or reset).';

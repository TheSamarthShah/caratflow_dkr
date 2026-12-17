-- ============================================================================
-- Forced password change (S2). A password reset (by an OWNER/ADMIN, or the CLI
-- `user reset-password`) sets a temporary password and this flag. Sign-in then refuses with
-- PASSWORD_CHANGE_REQUIRED until the user picks a new password (POST api/auth/password/expired).
--
-- NOT NULL with a constant default: PostgreSQL 11+ adds it without rewriting the table. The previous
-- API version ignores the column; during that one-release overlap a reset user could still sign in
-- with the temporary password without changing it, which needs that password anyway.
-- ============================================================================

ALTER TABLE control.client_login
    ADD COLUMN must_change_password BOOLEAN NOT NULL DEFAULT FALSE;

COMMENT ON COLUMN control.client_login.must_change_password IS
    'Set by a password reset: sign-in refuses until the user sets a new password.';

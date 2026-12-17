-- ============================================================================
-- Refresh sessions (rotating refresh tokens). Control DB only: a session belongs to a login,
-- and logins live here. New tables only, so the previous API version (which ignores them)
-- keeps running on this schema.
--
-- One sign-in = one session. Every refresh replaces the session's current token with a new one
-- (rotation). Only SHA-256 hashes are stored: the raw token exists only in the user's HttpOnly
-- cookie, so a leaked table cannot be replayed. A token that was already replaced and comes back
-- after the short grace window is treated as stolen: the whole session is revoked.
-- ============================================================================

CREATE TABLE control.refresh_session (
    id              BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    login_id        BIGINT      NOT NULL REFERENCES control.client_login(id),
    branch_id       BIGINT      NOT NULL,  -- core.branches.id chosen at sign-in (client DB: no FK)
    created_at      TIMESTAMPTZ NOT NULL,
    last_used_at    TIMESTAMPTZ NOT NULL,  -- idle timeout counts from here
    expires_at      TIMESTAMPTZ NOT NULL,  -- absolute end, whatever the activity
    revoked_at      TIMESTAMPTZ,
    revoked_reason  VARCHAR(20)
        CHECK (revoked_reason IN ('SIGN_OUT', 'REUSE', 'EXPIRED', 'DISABLED', 'PASSWORD_CHANGED')),
    CHECK ((revoked_at IS NULL) = (revoked_reason IS NULL))
);

-- "Revoke every open session of this login" (password change, disabled login).
CREATE INDEX ix_refresh_session_open_login ON control.refresh_session (login_id) WHERE revoked_at IS NULL;

CREATE TABLE control.refresh_token (
    id           BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    session_id   BIGINT      NOT NULL REFERENCES control.refresh_session(id) ON DELETE CASCADE,
    token_hash   BYTEA       NOT NULL UNIQUE CHECK (octet_length(token_hash) = 32), -- SHA-256 of the raw token
    created_at   TIMESTAMPTZ NOT NULL,
    replaced_at  TIMESTAMPTZ                                                       -- set by rotation
);

CREATE INDEX ix_refresh_token_session ON control.refresh_token (session_id);

COMMENT ON TABLE control.refresh_session IS 'One per sign-in. Revoked on sign-out, reuse, password change or disabled login.';
COMMENT ON TABLE control.refresh_token IS 'Hashes of a session''s refresh tokens; only the newest has replaced_at NULL.';

-- Safety net in the database, whoever changes the login (API, CLI, support with psql):
-- disabling a login or changing its password revokes all its open sessions.
-- The sign-in path that only upgrades the hash format (same password) sets
-- app.password_rehash = '1' for its transaction, so it does not sign the user out elsewhere.
CREATE OR REPLACE FUNCTION control.revoke_sessions_on_login_change() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    IF NEW.is_active IS DISTINCT FROM OLD.is_active AND NOT NEW.is_active THEN
        UPDATE control.refresh_session
        SET revoked_at = NOW(), revoked_reason = 'DISABLED'
        WHERE login_id = NEW.id AND revoked_at IS NULL;
    ELSIF NEW.password_hash IS DISTINCT FROM OLD.password_hash
          AND COALESCE(current_setting('app.password_rehash', true), '') <> '1' THEN
        UPDATE control.refresh_session
        SET revoked_at = NOW(), revoked_reason = 'PASSWORD_CHANGED'
        WHERE login_id = NEW.id AND revoked_at IS NULL;
    END IF;
    RETURN NEW;
END;
$$;

CREATE TRIGGER trg_client_login_revoke_sessions
    AFTER UPDATE OF is_active, password_hash ON control.client_login
    FOR EACH ROW EXECUTE FUNCTION control.revoke_sessions_on_login_change();

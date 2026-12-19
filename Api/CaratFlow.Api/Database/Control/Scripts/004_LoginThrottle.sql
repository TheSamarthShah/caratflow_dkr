-- ============================================================================
-- Failed sign-in counters for slow-down and temporary block (see LoginThrottle.cs).
-- One row per (scope, key):
--   LOGIN_IP  one login from one IP address: the only scope that blocks quickly, so one person
--             mistyping at a shop counter never blocks colleagues who share the shop's IP
--   LOGIN     one login from anywhere: slows down, then blocks only at a high count
--   IP        one IP for any login: catches someone trying many logins
-- key_hash is SHA-256 of the key text, never the text: people sometimes type their password into
-- the login field, and that must not end up stored in clear.
-- New table only: the previous API version ignores it.
-- ============================================================================

CREATE TABLE control.login_throttle (
    scope          VARCHAR(10) NOT NULL CHECK (scope IN ('LOGIN_IP', 'LOGIN', 'IP')),
    key_hash       BYTEA       NOT NULL CHECK (octet_length(key_hash) = 32),
    failures       INT         NOT NULL DEFAULT 0,
    window_start   TIMESTAMPTZ NOT NULL,
    blocked_until  TIMESTAMPTZ,
    PRIMARY KEY (scope, key_hash)
);

-- Old rows are deleted by the API (window long over, no block): this index finds them.
CREATE INDEX ix_login_throttle_window ON control.login_throttle (window_start);

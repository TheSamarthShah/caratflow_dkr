-- ============================================================================
-- CONTROL DATABASE (caratflow_control): one per deployment, NOT per client.
-- Holds the client list, logins, and system-wide message texts.
-- This is the ONLY place a client_id column exists (D1): it tells us which
-- client database a login belongs to. Client databases never carry it.
-- ============================================================================

CREATE SCHEMA IF NOT EXISTS control;
COMMENT ON SCHEMA control IS 'Clients and their logins. Decides which client database a request may open.';

-- Message tables keep the schema name "core" so the message seeds are the same
-- SQL that used to run in the client database.
CREATE SCHEMA IF NOT EXISTS core;
COMMENT ON SCHEMA core IS 'System-wide message definitions and translations.';

-- 1. Clients: one row per client database
CREATE TABLE control.client (
    id          BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    code        VARCHAR(30)  NOT NULL UNIQUE CHECK (code = upper(code)), -- typed at login, stored upper-case
    name        VARCHAR(200) NOT NULL,
    db_name     VARCHAR(63)  NOT NULL UNIQUE,                            -- 63 = PostgreSQL identifier limit
    status      VARCHAR(15)  NOT NULL DEFAULT 'ACTIVE'
                    CHECK (status IN ('ACTIVE', 'SUSPENDED')),
    created_at  TIMESTAMPTZ  NOT NULL DEFAULT NOW()
);

-- 2. Logins: a login belongs to one client and maps to one user in that client's database
CREATE TABLE control.client_login (
    id             BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    client_id      BIGINT       NOT NULL REFERENCES control.client(id),
    login_name     VARCHAR(60)  NOT NULL CHECK (login_name = lower(login_name)), -- compared case-insensitively
    user_id        VARCHAR(60)  NOT NULL, -- core.users.id in the client database (no FK: other database)
    password_hash  TEXT         NOT NULL, -- ASP.NET Core PasswordHasher (PBKDF2); never plain text
    is_active      BOOLEAN      NOT NULL DEFAULT TRUE,
    last_login_at  TIMESTAMPTZ,
    created_at     TIMESTAMPTZ  NOT NULL DEFAULT NOW(),
    updated_at     TIMESTAMPTZ  NOT NULL DEFAULT NOW(),
    CONSTRAINT uq_client_login_name UNIQUE (client_id, login_name),
    CONSTRAINT uq_client_login_user UNIQUE (client_id, user_id)
);

-- 3. Languages (system-wide)
CREATE TABLE core.languages (
    code         VARCHAR(10) PRIMARY KEY,
    name         VARCHAR(50) NOT NULL,
    native_name  VARCHAR(50) NOT NULL,
    is_default   BOOLEAN     NOT NULL DEFAULT FALSE,
    is_active    BOOLEAN     NOT NULL DEFAULT TRUE,
    created_at   TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at   TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- 4. Message definitions (behaviour and metadata, once per code)
CREATE TABLE core.app_messages (
    code          VARCHAR(80) PRIMARY KEY,
    module        VARCHAR(30) NOT NULL DEFAULT 'COMMON',
    scope         VARCHAR(10) NOT NULL DEFAULT 'SERVER'
                      CHECK (scope IN ('SERVER', 'CLIENT', 'BOTH')),
    severity      VARCHAR(15) NOT NULL DEFAULT 'INFO'
                      CHECK (severity IN ('SUCCESS', 'INFO', 'WARNING', 'ERROR')),
    display_type  VARCHAR(15) NOT NULL DEFAULT 'TOAST'
                      CHECK (display_type IN ('TOAST', 'DIALOG', 'INLINE', 'BANNER')),
    is_active     BOOLEAN     NOT NULL DEFAULT TRUE,
    created_at    TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at    TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- 5. Translations (text per language; supports {{named}} placeholders)
CREATE TABLE core.app_message_translations (
    message_code  VARCHAR(80) NOT NULL REFERENCES core.app_messages(code) ON DELETE CASCADE,
    lang_code     VARCHAR(10) NOT NULL REFERENCES core.languages(code),
    title         VARCHAR(120),
    message_text  TEXT        NOT NULL,
    created_at    TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at    TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (message_code, lang_code)
);

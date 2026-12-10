-- ============================================================================
-- CORE SCHEMA: Branches, Users, Parties, Purities, Units, Rates, Taxes, Settings
-- ============================================================================

-- 1. Branches / Showrooms
CREATE TABLE core.branches (
    id              BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    code            VARCHAR(20)  NOT NULL UNIQUE,
    name            VARCHAR(150) NOT NULL,
    gstin           VARCHAR(15),
	bis_license_no 	VARCHAR(30),
    phone           VARCHAR(20),
    address         TEXT,
    city            VARCHAR(100),
    state_code      VARCHAR(5),  -- GST state code (e.g., '24' for Gujarat)
    is_default      BOOLEAN      NOT NULL DEFAULT FALSE,
    is_active       BOOLEAN      NOT NULL DEFAULT TRUE,
    created_at      TIMESTAMPTZ  NOT NULL DEFAULT NOW(),
    created_by      VARCHAR(60),
    updated_at      TIMESTAMPTZ  NOT NULL DEFAULT NOW(),
    updated_by      VARCHAR(60),
    discontinued_at TIMESTAMPTZ,
    discontinued_by VARCHAR(60)
);

-- 2. Users (String User IDs — supports custom codes, usernames, or UUIDs)
CREATE TABLE core.users (
    id              VARCHAR(60)  PRIMARY KEY,
    branch_id       BIGINT       NOT NULL REFERENCES core.branches(id),
    username        VARCHAR(60)  NOT NULL UNIQUE,
    full_name       VARCHAR(150) NOT NULL,
    email           VARCHAR(150) UNIQUE,
    phone           VARCHAR(20),
    password_hash   TEXT         NOT NULL,
    role            VARCHAR(30)  NOT NULL DEFAULT 'STAFF', -- ADMIN, MANAGER, CASHIER, AUDITOR
    is_active       BOOLEAN      NOT NULL DEFAULT TRUE,
    created_at      TIMESTAMPTZ  NOT NULL DEFAULT NOW(),
    created_by      VARCHAR(60)  REFERENCES core.users(id),
    updated_at      TIMESTAMPTZ  NOT NULL DEFAULT NOW(),
    updated_by      VARCHAR(60)  REFERENCES core.users(id),
    discontinued_at TIMESTAMPTZ,
    discontinued_by VARCHAR(60)  REFERENCES core.users(id)
);

-- Link core.branches audit columns to core.users now that core.users exists
ALTER TABLE core.branches
    ADD CONSTRAINT fk_branches_created_by      FOREIGN KEY (created_by)      REFERENCES core.users(id),
    ADD CONSTRAINT fk_branches_updated_by      FOREIGN KEY (updated_by)      REFERENCES core.users(id),
    ADD CONSTRAINT fk_branches_discontinued_by FOREIGN KEY (discontinued_by) REFERENCES core.users(id);

-- 3. Parties (Unified master: Customers, Suppliers, Labour/Artisans, Hallmarking Centers)
CREATE TABLE core.parties (
    id                  BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    branch_id           BIGINT       REFERENCES core.branches(id), -- NULL = shared across branches
    party_code          VARCHAR(30)  NOT NULL UNIQUE,
    name                VARCHAR(200) NOT NULL,
    trade_name          VARCHAR(200),
    phone               VARCHAR(20),
    alt_phone           VARCHAR(20),
    email               VARCHAR(150),
    address             TEXT,
    city                VARCHAR(100),
    state_code          VARCHAR(5),
    is_customer         BOOLEAN      NOT NULL DEFAULT FALSE,
    is_supplier         BOOLEAN      NOT NULL DEFAULT FALSE,
    is_labour           BOOLEAN      NOT NULL DEFAULT FALSE,
    is_hallmark_center  BOOLEAN      NOT NULL DEFAULT FALSE,
    gstin               VARCHAR(15),
    pan_number          VARCHAR(10),
    aadhaar_last4       VARCHAR(4),
    credit_limit_inr    NUMERIC(14, 2) NOT NULL DEFAULT 0,
    metal_limit_grams   NUMERIC(12, 4) NOT NULL DEFAULT 0,
    is_active           BOOLEAN      NOT NULL DEFAULT TRUE,
    created_at          TIMESTAMPTZ  NOT NULL DEFAULT NOW(),
    created_by          VARCHAR(60)  REFERENCES core.users(id),
    updated_at          TIMESTAMPTZ  NOT NULL DEFAULT NOW(),
    updated_by          VARCHAR(60)  REFERENCES core.users(id),
    discontinued_at     TIMESTAMPTZ,
    discontinued_by     VARCHAR(60)  REFERENCES core.users(id)
);

CREATE INDEX idx_core_parties_phone ON core.parties(phone);
CREATE INDEX idx_core_parties_roles ON core.parties(is_customer, is_supplier, is_labour);

-- 4. Metal Purities (Drives deterministic fine-metal 999g conversions)
CREATE TABLE core.metal_purities (
    id                  BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    code                VARCHAR(20)    NOT NULL UNIQUE, -- e.g., AU999, AU916, AU750, AG999, PT950
    name                VARCHAR(60)    NOT NULL,        -- e.g., '24K Gold (999)', '22K Gold (916)'
    metal_type          VARCHAR(20)    NOT NULL,        -- GOLD, SILVER, PLATINUM
    touch_percent       NUMERIC(6, 3)  NOT NULL CHECK (touch_percent > 0 AND touch_percent <= 100),
    is_fine_reference   BOOLEAN        NOT NULL DEFAULT FALSE,
    is_active           BOOLEAN        NOT NULL DEFAULT TRUE,
    created_at          TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
    created_by          VARCHAR(60)    REFERENCES core.users(id),
    updated_at          TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
    updated_by          VARCHAR(60)    REFERENCES core.users(id),
    discontinued_at     TIMESTAMPTZ,
    discontinued_by     VARCHAR(60)    REFERENCES core.users(id)
);

-- 5. Measurement Units (Grams, Carats, Milligrams, Pieces)
CREATE TABLE core.units (
    id                  BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    code                VARCHAR(10)    NOT NULL UNIQUE, -- GM, CT, MG, PCS
    name                VARCHAR(50)    NOT NULL,
    conversion_to_grams NUMERIC(12, 6),                 -- 1 GM = 1.0, 1 CT = 0.2, NULL for PCS
    is_active           BOOLEAN        NOT NULL DEFAULT TRUE,
    created_at          TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
    created_by          VARCHAR(60)    REFERENCES core.users(id),
    updated_at          TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
    updated_by          VARCHAR(60)    REFERENCES core.users(id),
    discontinued_at     TIMESTAMPTZ,
    discontinued_by     VARCHAR(60)    REFERENCES core.users(id)
);

-- 6. Daily Metal Rates (Timestamped for intraday rate changes - basic audit only)
CREATE TABLE core.daily_rates (
    id                  BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    branch_id           BIGINT         REFERENCES core.branches(id),
    purity_id           BIGINT         NOT NULL REFERENCES core.metal_purities(id),
    effective_from      TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
    sell_rate_per_gram  NUMERIC(12, 4) NOT NULL CHECK (sell_rate_per_gram > 0),
    buy_rate_per_gram   NUMERIC(12, 4) NOT NULL CHECK (buy_rate_per_gram > 0),
    created_at          TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
    created_by          VARCHAR(60)    REFERENCES core.users(id),
    updated_at          TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
    updated_by          VARCHAR(60)    REFERENCES core.users(id)
);

CREATE INDEX idx_core_daily_rates_lookup
    ON core.daily_rates(purity_id, effective_from DESC);

-- 7. Tax Rules (GST slabs by HSN/SAC)
CREATE TABLE core.tax_rules (
    id                  BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    code                VARCHAR(30)    NOT NULL UNIQUE, -- GST_3_JEWELLERY, GST_5_LABOUR, GST_18_SERVICE
    name                VARCHAR(100)   NOT NULL,
    hsn_sac_code        VARCHAR(12)    NOT NULL,        -- e.g., '7113' (jewelry), '9988' (job work)
    cgst_percent        NUMERIC(5, 2)  NOT NULL DEFAULT 0,
    sgst_percent        NUMERIC(5, 2)  NOT NULL DEFAULT 0,
    igst_percent        NUMERIC(5, 2)  NOT NULL DEFAULT 0,
    is_active           BOOLEAN        NOT NULL DEFAULT TRUE,
    created_at          TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
    created_by          VARCHAR(60)    REFERENCES core.users(id),
    updated_at          TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
    updated_by          VARCHAR(60)    REFERENCES core.users(id),
    discontinued_at     TIMESTAMPTZ,
    discontinued_by     VARCHAR(60)    REFERENCES core.users(id)
);

-- 8. System Settings & Feature Flags (For tier gating without separate DBs)
CREATE TABLE core.system_settings (
    key                 VARCHAR(100) PRIMARY KEY,
    value               JSONB        NOT NULL,
    description         TEXT,
    updated_at          TIMESTAMPTZ  NOT NULL DEFAULT NOW(),
    updated_by          VARCHAR(60)  REFERENCES core.users(id)
);

-- 1. Supported Languages Master
CREATE TABLE core.languages (
    code            VARCHAR(10)  PRIMARY KEY, -- 'en', 'gu', 'hi'
    name            VARCHAR(50)  NOT NULL,    -- 'English', 'Gujarati'
    native_name     VARCHAR(50)  NOT NULL,    -- 'English', 'ગુજરાતી'
    is_default      BOOLEAN      NOT NULL DEFAULT FALSE,
    is_active       BOOLEAN      NOT NULL DEFAULT TRUE,
    created_at      TIMESTAMPTZ  NOT NULL DEFAULT NOW(),
    created_by      VARCHAR(60)  REFERENCES core.users(id),
    updated_at      TIMESTAMPTZ  NOT NULL DEFAULT NOW(),
    updated_by      VARCHAR(60)  REFERENCES core.users(id),
    discontinued_at TIMESTAMPTZ,
    discontinued_by VARCHAR(60)  REFERENCES core.users(id)
);

-- 2. Message Definitions (Behavior & Metadata — stored ONCE per code)
CREATE TABLE core.app_messages (
    code            VARCHAR(80)  PRIMARY KEY, -- e.g., 'PARTY_CREATED', 'CREDIT_LIMIT_EXCEEDED'
    module          VARCHAR(30)  NOT NULL DEFAULT 'COMMON',
    scope           VARCHAR(10)  NOT NULL DEFAULT 'SERVER'
                        CHECK (scope IN ('SERVER', 'CLIENT', 'BOTH')),
    severity        VARCHAR(15)  NOT NULL DEFAULT 'INFO'
                        CHECK (severity IN ('SUCCESS', 'INFO', 'WARNING', 'ERROR')),
    display_type    VARCHAR(15)  NOT NULL DEFAULT 'TOAST'
                        CHECK (display_type IN ('TOAST', 'DIALOG', 'INLINE', 'BANNER')),
    is_active       BOOLEAN      NOT NULL DEFAULT TRUE,
    created_at      TIMESTAMPTZ  NOT NULL DEFAULT NOW(),
    created_by      VARCHAR(60)  REFERENCES core.users(id),
    updated_at      TIMESTAMPTZ  NOT NULL DEFAULT NOW(),
    updated_by      VARCHAR(60)  REFERENCES core.users(id),
    discontinued_at TIMESTAMPTZ,
    discontinued_by VARCHAR(60)  REFERENCES core.users(id)
);

-- 3. Translations (Text per language — basic audit)
CREATE TABLE core.app_message_translations (
    message_code    VARCHAR(80)  NOT NULL REFERENCES core.app_messages(code) ON DELETE CASCADE,
    lang_code       VARCHAR(10)  NOT NULL REFERENCES core.languages(code),
    title           VARCHAR(120),             -- Optional header for TOAST / DIALOG
    message_text    TEXT         NOT NULL,    -- Supports {{named}} placeholders
    created_at      TIMESTAMPTZ  NOT NULL DEFAULT NOW(),
    created_by      VARCHAR(60)  REFERENCES core.users(id),
    updated_at      TIMESTAMPTZ  NOT NULL DEFAULT NOW(),
    updated_by      VARCHAR(60)  REFERENCES core.users(id),
    PRIMARY KEY (message_code, lang_code)
);
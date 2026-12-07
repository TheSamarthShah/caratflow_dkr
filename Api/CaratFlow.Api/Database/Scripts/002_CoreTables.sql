-- ============================================================================
-- CORE SCHEMA: Branches, Users, Parties, Purities, Units, Rates, Taxes, Settings
-- ============================================================================

-- 1. Branches / Showrooms
CREATE TABLE core.branches (
    id              BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    code            VARCHAR(20)  NOT NULL UNIQUE,
    name            VARCHAR(150) NOT NULL,
    gstin           VARCHAR(15),
    phone           VARCHAR(20),
    address         TEXT,
    city            VARCHAR(100),
    state_code      VARCHAR(5),  -- GST state code (e.g., '24' for Gujarat)
    is_default      BOOLEAN      NOT NULL DEFAULT FALSE,
    is_active       BOOLEAN      NOT NULL DEFAULT TRUE,
    created_at      TIMESTAMPTZ  NOT NULL DEFAULT NOW(),
    updated_at      TIMESTAMPTZ  NOT NULL DEFAULT NOW()
);

-- 2. Users (App logins & audit actors)
CREATE TABLE core.users (
    id              BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    branch_id       BIGINT       NOT NULL REFERENCES core.branches(id),
    username        VARCHAR(60)  NOT NULL UNIQUE,
    full_name       VARCHAR(150) NOT NULL,
    email           VARCHAR(150) UNIQUE,
    phone           VARCHAR(20),
    password_hash   TEXT         NOT NULL,
    role            VARCHAR(30)  NOT NULL DEFAULT 'STAFF', -- ADMIN, MANAGER, CASHIER, AUDITOR
    is_active       BOOLEAN      NOT NULL DEFAULT TRUE,
    created_at      TIMESTAMPTZ  NOT NULL DEFAULT NOW(),
    updated_at      TIMESTAMPTZ  NOT NULL DEFAULT NOW()
);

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
    -- Multi-role flags (a supplier can also be a customer or labour party)
    is_customer         BOOLEAN      NOT NULL DEFAULT FALSE,
    is_supplier         BOOLEAN      NOT NULL DEFAULT FALSE,
    is_labour           BOOLEAN      NOT NULL DEFAULT FALSE,
    is_hallmark_center  BOOLEAN      NOT NULL DEFAULT FALSE,
    -- KYC & Compliance (Required for >= ₹2L transactions / B2B GST)
    gstin               VARCHAR(15),
    pan_number          VARCHAR(10),
    aadhaar_last4       VARCHAR(4),
    -- Credit & Metal Exposure Limits
    credit_limit_inr    NUMERIC(14, 2) NOT NULL DEFAULT 0,
    metal_limit_grams   NUMERIC(12, 4) NOT NULL DEFAULT 0,
    is_active           BOOLEAN      NOT NULL DEFAULT TRUE,
    created_at          TIMESTAMPTZ  NOT NULL DEFAULT NOW(),
    updated_at          TIMESTAMPTZ  NOT NULL DEFAULT NOW()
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
    is_fine_reference   BOOLEAN        NOT NULL DEFAULT FALSE, -- TRUE for 999 fine metal
    is_active           BOOLEAN        NOT NULL DEFAULT TRUE,
    created_at          TIMESTAMPTZ    NOT NULL DEFAULT NOW()
);

-- 5. Measurement Units (Grams, Carats, Milligrams, Pieces)
CREATE TABLE core.units (
    id                  BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    code                VARCHAR(10)    NOT NULL UNIQUE, -- GM, CT, MG, PCS
    name                VARCHAR(50)    NOT NULL,
    conversion_to_grams NUMERIC(12, 6),                 -- 1 GM = 1.0, 1 CT = 0.2, NULL for PCS
    is_active           BOOLEAN        NOT NULL DEFAULT TRUE
);

-- 6. Daily Metal Rates (Timestamped for intraday rate changes)
CREATE TABLE core.daily_rates (
    id                  BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    branch_id           BIGINT         REFERENCES core.branches(id), -- NULL = global rate
    purity_id           BIGINT         NOT NULL REFERENCES core.metal_purities(id),
    effective_from      TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
    sell_rate_per_gram  NUMERIC(12, 2) NOT NULL CHECK (sell_rate_per_gram > 0),
    buy_rate_per_gram   NUMERIC(12, 2) NOT NULL CHECK (buy_rate_per_gram > 0),
    created_by          BIGINT         REFERENCES core.users(id),
    created_at          TIMESTAMPTZ    NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_core_daily_rates_lookup
    ON core.daily_rates(purity_id, effective_from DESC);

-- 7. Tax Rules (GST slabs by HSN/SAC)
CREATE TABLE core.tax_rules (
    id                  BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    code                VARCHAR(30)    NOT NULL UNIQUE, -- GST_3_GOLD, GST_5_LABOUR, GST_18_SERVICE
    name                VARCHAR(100)   NOT NULL,
    hsn_sac_code        VARCHAR(12)    NOT NULL,        -- e.g., '7113' (jewelry), '9988' (job work)
    cgst_percent        NUMERIC(5, 2)  NOT NULL DEFAULT 0,
    sgst_percent        NUMERIC(5, 2)  NOT NULL DEFAULT 0,
    igst_percent        NUMERIC(5, 2)  NOT NULL DEFAULT 0,
    is_active           BOOLEAN        NOT NULL DEFAULT TRUE
);

-- 8. System Settings & Feature Flags (For tier gating without separate DBs)
CREATE TABLE core.system_settings (
    key                 VARCHAR(100) PRIMARY KEY,
    value               JSONB        NOT NULL,
    description         TEXT,
    updated_at          TIMESTAMPTZ  NOT NULL DEFAULT NOW()
);
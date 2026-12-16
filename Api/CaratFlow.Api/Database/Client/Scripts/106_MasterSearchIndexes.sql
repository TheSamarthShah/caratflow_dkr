-- ============================================================================
-- Indexes for the master lists and lookups (party search, rate history). Indexes only: no column
-- changes, so the previous API version runs unchanged on this schema.
-- ============================================================================

-- pg_trgm makes "contains" searches (ILIKE '%ram%') use an index instead of scanning every party.
-- It is a TRUSTED extension (PostgreSQL 13+), so the database owner may create it without superuser.
CREATE EXTENSION IF NOT EXISTS pg_trgm;

CREATE INDEX IF NOT EXISTS idx_core_parties_name_trgm
    ON core.parties USING gin (name gin_trgm_ops);

-- Exact-code lookups compare lower(party_code): the UNIQUE index on party_code can't serve that.
CREATE INDEX IF NOT EXISTS idx_core_parties_code_lower
    ON core.parties (lower(party_code));

-- Rate list / history: newest first within a branch (NULL branch = all branches).
CREATE INDEX IF NOT EXISTS idx_core_daily_rates_branch_time
    ON core.daily_rates (branch_id, effective_from DESC);

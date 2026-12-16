-- ============================================================================
-- D7: PAN is stored encrypted (AES-GCM, see Common/Security/PanProtector.cs) with an HMAC for
-- exact-match lookup and the last 4 characters for display. aadhaar_last4 is dropped.
--
-- Backward compatibility: no released API version reads or writes pan_number or aadhaar_last4
-- (there is no party repository yet), so dropping them now cannot break the previous version.
-- ============================================================================

-- 1. Refuse to drop a plaintext PAN that nobody has encrypted yet. The key is not in the database,
--    so SQL cannot encrypt it: such a database needs a one-off backfill first.
DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM core.parties WHERE pan_number IS NOT NULL AND btrim(pan_number) <> '') THEN
        RAISE EXCEPTION 'core.parties.pan_number holds plaintext PANs: encrypt them into pan_enc / pan_hmac before this migration.';
    END IF;
END;
$$;

ALTER TABLE core.parties
    ADD COLUMN IF NOT EXISTS pan_enc   BYTEA,       -- [key id:1][nonce:12][ciphertext:10][tag:16]
    ADD COLUMN IF NOT EXISTS pan_hmac  BYTEA,       -- HMAC-SHA256 of the normalized PAN, per-client key
    ADD COLUMN IF NOT EXISTS pan_last4 VARCHAR(4);  -- shown as XXXXXX123A; never enough to identify

ALTER TABLE core.parties
    DROP COLUMN IF EXISTS pan_number,
    DROP COLUMN IF EXISTS aadhaar_last4;

-- All three are set together or not at all.
ALTER TABLE core.parties
    ADD CONSTRAINT ck_parties_pan_all_or_none CHECK (
        (pan_enc IS NULL AND pan_hmac IS NULL AND pan_last4 IS NULL)
        OR (pan_enc IS NOT NULL AND pan_hmac IS NOT NULL AND pan_last4 IS NOT NULL));

-- Not UNIQUE: one PAN can legitimately sit on several parties (a proprietor and their firm).
CREATE INDEX IF NOT EXISTS idx_core_parties_pan_hmac ON core.parties (pan_hmac) WHERE pan_hmac IS NOT NULL;

-- ============================================================================
-- O2: a refresh session can end with reason RESTORED: restore.sh ends every session a restored backup
-- brought back (until now it had to say EXPIRED). restore.sh still uses EXPIRED when it restores a backup
-- made before this script, whose constraint does not allow RESTORED yet.
-- Backward compatible: the previous API version never writes RESTORED and only stores the reason.
-- ============================================================================

-- The CHECK of script 003 has a generated name: find it by its column instead of guessing.
DO $$
DECLARE
    c TEXT;
BEGIN
    FOR c IN
        SELECT con.conname FROM pg_constraint con
        WHERE con.conrelid = 'control.refresh_session'::regclass AND con.contype = 'c'
          AND pg_get_constraintdef(con.oid) LIKE '%revoked_reason%'
          AND pg_get_constraintdef(con.oid) LIKE '%SIGN_OUT%'
    LOOP
        EXECUTE format('ALTER TABLE control.refresh_session DROP CONSTRAINT %I', c);
    END LOOP;
END $$;

ALTER TABLE control.refresh_session ADD CONSTRAINT ck_refresh_session_revoked_reason
    CHECK (revoked_reason IN ('SIGN_OUT', 'REUSE', 'EXPIRED', 'DISABLED', 'PASSWORD_CHANGED', 'RESTORED'));

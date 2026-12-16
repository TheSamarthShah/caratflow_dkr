-- ============================================================================
-- D6: only the client's OWNER may void a posted document. Until now the provisioned owner had role
-- 'ADMIN', so any later admin would have been able to void too. 'OWNER' is now its own role.
-- core.users.role has no CHECK constraint, so this is a data change only: the previous API version,
-- which never reads role, keeps working.
-- ============================================================================

-- 1. The provisioner creates the owner as the first user, inside a transaction whose acting user is
--    the owner itself, so the owner's row is the one that created itself.
UPDATE core.users
SET role = 'OWNER'
WHERE role = 'ADMIN'
  AND created_by = id;

-- 2. Databases seeded without session context (the DEV client) have no such row: promote the oldest
--    ADMIN, but only when no OWNER exists, so a real client is never given a second owner.
UPDATE core.users
SET role = 'OWNER'
WHERE id = (
        SELECT id FROM core.users
        WHERE role = 'ADMIN'
        ORDER BY created_at, id
        LIMIT 1)
  AND NOT EXISTS (SELECT 1 FROM core.users WHERE role = 'OWNER');

COMMENT ON COLUMN core.users.role IS 'OWNER (exactly the provisioned owner; only role that may void posted documents), ADMIN, MANAGER, CASHIER, AUDITOR';

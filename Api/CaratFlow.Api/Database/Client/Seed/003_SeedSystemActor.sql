-- ============================================================================
-- The day summary's system actor (D23): what the summary worker writes is recorded under this name. Nobody can sign in with
-- it: no login, never active, and an id no login name may have (migration 123). In the seeds, not in 123: a new database
-- gets its first branch from seed 001. Idempotent (DbUp RunAlways).
-- ============================================================================
INSERT INTO core.users (id, branch_id, username, full_name, role, is_active)
SELECT 'SYSTEM:SUMMARY', b.id, 'SYSTEM:SUMMARY', 'Day summary (automatic)', 'SYSTEM', FALSE
FROM core.branches b ORDER BY b.is_default DESC, b.id LIMIT 1
ON CONFLICT DO NOTHING;

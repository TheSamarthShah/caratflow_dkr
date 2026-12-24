-- ============================================================================
-- Codes the server sends as a bare code (no text), which the browser puts in words itself: they need scope BOTH, or
-- the browser never gets their text and shows the code (ClientTextTests lists every such code).
--   HUID_MISSING: the warning of a tag saved without HUID (TagSaveResponse.Warnings), seeded SERVER in 019.
-- Idempotent (DbUp RunAlways): only widens SERVER to BOTH, never narrows a scope.
-- ============================================================================

UPDATE core.app_messages SET scope = 'BOTH', updated_at = NOW()
WHERE code IN ('HUID_MISSING') AND scope = 'SERVER';

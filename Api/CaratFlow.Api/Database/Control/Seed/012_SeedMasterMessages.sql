-- ============================================================================
-- Server messages of the lookup endpoint and the master slices (parties, daily rates).
-- Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING. Placeholders use {{name}}.
-- ============================================================================

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES
    ('LOOKUP_NOT_REGISTERED', 'COMMON', 'SERVER', 'ERROR', 'TOAST'),
    ('LOOKUP_PARAM_REQUIRED', 'COMMON', 'SERVER', 'ERROR', 'INLINE')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
VALUES
    ('LOOKUP_NOT_REGISTERED', 'en', NULL, 'This search is not available. Please contact support.'),
    ('LOOKUP_PARAM_REQUIRED', 'en', NULL, 'Fill in the field this search depends on first.')
ON CONFLICT (message_code, lang_code) DO NOTHING;

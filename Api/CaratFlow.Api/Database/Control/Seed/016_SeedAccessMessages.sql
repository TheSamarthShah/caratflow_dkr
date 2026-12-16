-- ============================================================================
-- Roles and sessions (D14). Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING.
-- ============================================================================

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES
    ('PERMISSION_DENIED',   'AUTH', 'SERVER', 'ERROR', 'TOAST'),
    ('PASSWORD_INCORRECT',  'AUTH', 'SERVER', 'ERROR', 'INLINE'),
    ('PASSWORD_TOO_SHORT',  'AUTH', 'SERVER', 'ERROR', 'INLINE')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
VALUES
    ('PERMISSION_DENIED',  'en', NULL, 'Your role does not allow this. Ask the owner or a manager.'),
    ('PASSWORD_INCORRECT', 'en', NULL, 'The current password is incorrect.'),
    ('PASSWORD_TOO_SHORT', 'en', NULL, 'The new password must have at least {{min}} characters.')
ON CONFLICT (message_code, lang_code) DO NOTHING;

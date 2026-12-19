-- ============================================================================
-- Role / permission messages (Idempotent - safe for DbUp RunAlways).
-- ============================================================================

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES
    ('PERMISSION_DENIED', 'AUTH', 'SERVER', 'ERROR', 'TOAST')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
VALUES
    ('PERMISSION_DENIED', 'en', NULL, 'Your role does not allow this. Ask a manager or the owner.')
ON CONFLICT (message_code, lang_code) DO NOTHING;

-- ============================================================================
-- General server failures (GlobalExceptionHandler), and the texts of the app-wide message host.
-- These codes had no text: the screen showed the bare code.
-- Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING.
-- ============================================================================
INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES
    ('INTERNAL_ERROR',   'COMMON', 'SERVER', 'ERROR', 'TOAST'),
    ('DUPLICATE_RECORD', 'COMMON', 'SERVER', 'ERROR', 'TOAST'),
    ('RECORD_IN_USE',    'COMMON', 'SERVER', 'ERROR', 'TOAST'),
    ('CF_MESSAGE_TITLE', 'COMMON', 'CLIENT', 'INFO',  'INLINE')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
VALUES
    -- traceId: the same id is in the server's log. A shop reads it out on the phone.
    ('INTERNAL_ERROR',   'en', NULL, 'Something went wrong on the server. Tell support this number: {{traceId}}'),
    ('DUPLICATE_RECORD', 'en', NULL, 'This already exists. Change the code or name, then save again.'),
    ('RECORD_IN_USE',    'en', NULL, 'This can''t be saved or deleted, because other records depend on it.'),
    ('CF_MESSAGE_TITLE', 'en', NULL, 'Message')
ON CONFLICT (message_code, lang_code) DO NOTHING;

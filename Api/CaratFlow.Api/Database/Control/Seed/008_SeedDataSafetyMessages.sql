-- ============================================================================
-- Posted documents (D6) and PAN (D7) messages (Idempotent - safe for DbUp RunAlways).
-- ============================================================================

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES
    ('DOCUMENT_POSTED',      'COMMON', 'SERVER', 'ERROR', 'DIALOG'),
    ('DOCUMENT_NOT_POSTED',  'COMMON', 'SERVER', 'ERROR', 'TOAST'),
    ('VOID_REASON_REQUIRED', 'COMMON', 'SERVER', 'ERROR', 'INLINE'),
    ('VOID_OWNER_ONLY',      'COMMON', 'SERVER', 'ERROR', 'DIALOG'),
    ('PAN_INVALID',          'CORE',   'BOTH',   'ERROR', 'INLINE'),
    ('PAN_DECRYPT_FAILED',   'CORE',   'SERVER', 'ERROR', 'DIALOG')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
VALUES
    ('DOCUMENT_POSTED',      'en', 'Document is posted', 'This document is posted and cannot be changed or deleted. Ask the owner to void it, or issue a credit note.'),
    ('DOCUMENT_NOT_POSTED',  'en', NULL, 'Only a posted document can be voided. Edit or delete the draft instead.'),
    ('VOID_REASON_REQUIRED', 'en', NULL, 'Enter a reason for voiding.'),
    ('VOID_OWNER_ONLY',      'en', 'Owner only', 'Only the owner can void a posted document.'),
    ('PAN_INVALID',          'en', NULL, 'Enter a valid PAN (e.g. ABCDE1234F).'),
    ('PAN_DECRYPT_FAILED',   'en', NULL, 'The stored PAN could not be read. Please contact support.')
ON CONFLICT (message_code, lang_code) DO NOTHING;

-- ============================================================================
-- Login / client-access messages (Idempotent - safe for DbUp RunAlways).
-- ============================================================================

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES
    ('UNAUTHORIZED',        'AUTH', 'SERVER', 'ERROR', 'TOAST'),
    ('FORBIDDEN',           'AUTH', 'SERVER', 'ERROR', 'TOAST'),
    ('LOGIN_FAILED',        'AUTH', 'SERVER', 'ERROR', 'INLINE'),
    ('CLIENT_SUSPENDED',    'AUTH', 'SERVER', 'ERROR', 'DIALOG'),
    ('BRANCH_NOT_AVAILABLE','AUTH', 'SERVER', 'ERROR', 'INLINE')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
VALUES
    ('UNAUTHORIZED',         'en', NULL, 'Your session has ended. Please log in again.'),
    ('FORBIDDEN',            'en', NULL, 'You do not have access to this.'),
    ('LOGIN_FAILED',         'en', NULL, 'Client code, login name or password is incorrect.'),
    ('CLIENT_SUSPENDED',     'en', 'Account suspended', 'This account is suspended. Please contact support.'),
    ('BRANCH_NOT_AVAILABLE', 'en', NULL, 'This branch does not exist or is inactive.')
ON CONFLICT (message_code, lang_code) DO NOTHING;

-- ============================================================================
-- The language choice (sign-in form and top bar), and the three messages the browser wrote in English in its own
-- code until now: no answer from the server, an error answer without our envelope, and a crash of a screen (D9).
-- Hindi and Gujarati come from Translations/*.csv (seeds 900, 901).
-- Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING.
-- ============================================================================

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES ('LANG_CHOOSE',   'CORE', 'CLIENT', 'INFO',  'INLINE'),
       ('NETWORK_ERROR', 'CORE', 'CLIENT', 'ERROR', 'DIALOG'),
       ('HTTP_ERROR',    'CORE', 'CLIENT', 'ERROR', 'TOAST'),
       ('CLIENT_ERROR',  'CORE', 'CLIENT', 'ERROR', 'DIALOG')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
VALUES ('LANG_CHOOSE',   'en', NULL, 'Language'),
       ('NETWORK_ERROR', 'en', 'Connection failed', 'Unable to reach the CaratFlow server. Check your network connection.'),
       ('HTTP_ERROR',    'en', NULL, 'The server answered with an error ({{status}}). Try again.'),
       ('CLIENT_ERROR',  'en', 'Application error', 'Something went wrong on this screen. Reference ID: {{traceId}}')
ON CONFLICT (message_code, lang_code) DO NOTHING;

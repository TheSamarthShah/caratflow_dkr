-- ============================================================================
-- "Sign in again" (D14 "Two tabs, two people"): the button of the session banner. Client text. English only for now.
-- Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING.
-- ============================================================================

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES ('SESSION_SIGN_IN_AGAIN', 'CORE', 'CLIENT', 'INFO', 'INLINE')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, message_text)
VALUES ('SESSION_SIGN_IN_AGAIN', 'en', 'Sign in again')
ON CONFLICT (message_code, lang_code) DO NOTHING;

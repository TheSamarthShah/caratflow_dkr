-- ============================================================================
-- A new tag's save is safe to repeat (client migration 121). Its key belongs to a piece that is now at another branch:
-- refused, and that piece is not shown. Server message. English only for now: Hindi and Gujarati to follow.
-- Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING.
-- ============================================================================

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES ('TAG_SAVE_KEY_OTHER_BRANCH', 'INVENTORY', 'SERVER', 'ERROR', 'DIALOG')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
VALUES ('TAG_SAVE_KEY_OTHER_BRANCH', 'en', NULL, 'This piece was already saved and is now at another branch. Start a new piece and enter it again.')
ON CONFLICT (message_code, lang_code) DO NOTHING;

-- ============================================================================
-- Browser errors: the dialog for an error the app did not expect (with the reference that is in the server log), and
-- the notice when a screen can't be loaded because a new version was installed (with a Reload button; the app never
-- reloads by itself). Client texts. English only for now: Hindi and Gujarati to follow.
-- Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING.
-- ============================================================================

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES ('CLIENT_ERROR',    'COMMON', 'CLIENT', 'ERROR', 'DIALOG'),
       ('APP_NEW_VERSION', 'COMMON', 'CLIENT', 'INFO',  'INLINE'),
       ('CF_RELOAD',       'COMMON', 'CLIENT', 'INFO',  'INLINE')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
VALUES ('CLIENT_ERROR',    'en', 'Something went wrong', 'Something went wrong on this screen. Tell support this number: {{ref}}'),
       ('APP_NEW_VERSION', 'en', NULL, 'A new version of CaratFlow was installed, so this screen can''t be opened. Save your work, then press Reload.'),
       ('CF_RELOAD',       'en', NULL, 'Reload')
ON CONFLICT (message_code, lang_code) DO NOTHING;

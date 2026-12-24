-- ============================================================================
-- Two people in one browser (D14 "Two tabs, two people"): the banner of a tab whose browser sign-in is no longer its
-- own, and the refusals of what such a tab must not do. Client texts. English only for now.
-- Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING.
-- ============================================================================

CREATE TEMP TABLE tmp_session_tab_texts (code VARCHAR(100) PRIMARY KEY, caption TEXT NOT NULL) ON COMMIT DROP;
INSERT INTO tmp_session_tab_texts (code, caption) VALUES
    ('SESSION_OTHER_USER_UNTIL', '{{other}} is signed in in this browser now. This tab is still {{owner}}''s until {{until}}; after that its work stays on the screen and can be saved once {{owner}} signs in again.'),
    ('SESSION_OTHER_USER_ENDED', '{{other}} is signed in in this browser now. This tab is {{owner}}''s: its work stays on the screen and can be saved once {{owner}} signs in again.'),
    ('SESSION_TAB_ENDED',        'The sign-in of {{owner}} has ended. The work stays on this screen and can be saved once {{owner}} signs in again.'),
    ('SESSION_NOT_SIGNED_IN',    'Not sent: this tab is not signed in. Its work stays on the screen; see the message at the top.'),
    ('SESSION_OTHER_USER',       'Not in this tab: another person is signed in in this browser now.');

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
SELECT code, 'CORE', 'CLIENT', 'ERROR', 'INLINE' FROM tmp_session_tab_texts
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, message_text)
SELECT code, 'en', caption FROM tmp_session_tab_texts
ON CONFLICT (message_code, lang_code) DO NOTHING;

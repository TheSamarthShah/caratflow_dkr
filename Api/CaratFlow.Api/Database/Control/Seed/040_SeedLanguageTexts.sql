-- ============================================================================
-- The language choice (sign-in form and top bar), and two messages the browser wrote in English in its own code until
-- now: no answer from the server, and an error answer without our envelope (D9; a crash of a screen is in
-- 040_SeedBrowserErrorTexts);
-- and the grid paginator's captions, which Material ships in English only (CfPaginatorIntl).
-- Hindi and Gujarati come from Translations/*.csv (seeds 900, 901).
-- Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING.
-- ============================================================================

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES ('LANG_CHOOSE',   'CORE', 'CLIENT', 'INFO',  'INLINE'),
       ('NETWORK_ERROR', 'CORE', 'CLIENT', 'ERROR', 'DIALOG'),
       ('HTTP_ERROR',    'CORE', 'CLIENT', 'ERROR', 'TOAST'),
       ('CF_GRID_PER_PAGE',    'COMMON', 'CLIENT', 'INFO', 'INLINE'),
       ('CF_GRID_NEXT_PAGE',   'COMMON', 'CLIENT', 'INFO', 'INLINE'),
       ('CF_GRID_PREV_PAGE',   'COMMON', 'CLIENT', 'INFO', 'INLINE'),
       ('CF_GRID_FIRST_PAGE',  'COMMON', 'CLIENT', 'INFO', 'INLINE'),
       ('CF_GRID_LAST_PAGE',   'COMMON', 'CLIENT', 'INFO', 'INLINE'),
       ('CF_GRID_RANGE',       'COMMON', 'CLIENT', 'INFO', 'INLINE'),
       ('CF_GRID_RANGE_EMPTY', 'COMMON', 'CLIENT', 'INFO', 'INLINE')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
VALUES ('LANG_CHOOSE',   'en', NULL, 'Language'),
       ('NETWORK_ERROR', 'en', 'Connection failed', 'Unable to reach the CaratFlow server. Check your network connection.'),
       ('HTTP_ERROR',    'en', NULL, 'The server answered with an error ({{status}}). Try again.'),
       ('CF_GRID_PER_PAGE',    'en', NULL, 'Items per page:'),
       ('CF_GRID_NEXT_PAGE',   'en', NULL, 'Next page'),
       ('CF_GRID_PREV_PAGE',   'en', NULL, 'Previous page'),
       ('CF_GRID_FIRST_PAGE',  'en', NULL, 'First page'),
       ('CF_GRID_LAST_PAGE',   'en', NULL, 'Last page'),
       ('CF_GRID_RANGE',       'en', NULL, '{{start}} – {{end}} of {{length}}'),
       ('CF_GRID_RANGE_EMPTY', 'en', NULL, '0 of {{length}}')
ON CONFLICT (message_code, lang_code) DO NOTHING;

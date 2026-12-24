-- ============================================================================
-- Stock counts (D20, client migration 119): server messages, the scanning screen, the list, the result and its print.
-- English only for now. Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING.
-- ============================================================================

-- 1. Server messages
INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES ('STOCK_COUNT_FINAL',           'INVENTORY', 'SERVER', 'ERROR', 'DIALOG'),
       ('STOCK_COUNT_NOT_OPEN',        'INVENTORY', 'SERVER', 'ERROR', 'DIALOG'),
       ('STOCK_COUNT_APPEND_ONLY',     'INVENTORY', 'SERVER', 'ERROR', 'DIALOG'),
       ('STOCK_COUNT_ALREADY_OPEN',    'INVENTORY', 'SERVER', 'ERROR', 'DIALOG'),
       ('STOCK_COUNT_ENDED',           'INVENTORY', 'SERVER', 'ERROR', 'DIALOG'),
       ('STOCK_COUNT_REASON_REQUIRED', 'INVENTORY', 'SERVER', 'ERROR', 'INLINE')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
VALUES ('STOCK_COUNT_FINAL', 'en', 'Not allowed', 'A stock count that has ended never changes, and no count is deleted. Start a new count.'),
       ('STOCK_COUNT_NOT_OPEN', 'en', 'Count has ended', 'This stock count has ended, so nothing more can be scanned into it.'),
       ('STOCK_COUNT_APPEND_ONLY', 'en', 'Not allowed', 'The scans and the result of a stock count are never changed.'),
       ('STOCK_COUNT_ALREADY_OPEN', 'en', 'A count is open', 'This branch already has an open stock count. Close or cancel it first.'),
       ('STOCK_COUNT_ENDED', 'en', 'Count has ended', 'Stock count {{no}} was ended by {{by}} at {{at}}.'),
       ('STOCK_COUNT_REASON_REQUIRED', 'en', NULL, 'Say why the count is cancelled.')
ON CONFLICT (message_code, lang_code) DO NOTHING;

-- ============================================================================
-- Day close (D21, client migration 120): server messages, the closing screen, cash in and out, the list of days and the
-- print. English only for now. Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING.
-- ============================================================================

-- 1. Server messages
INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES ('CASH_APPEND_ONLY',           'CASH', 'SERVER', 'ERROR', 'DIALOG'),
       ('CASH_CORRECTION_INVALID',    'CASH', 'SERVER', 'ERROR', 'INLINE'),
       ('CASH_ALREADY_CORRECTED',     'CASH', 'SERVER', 'ERROR', 'INLINE'),
       ('CASH_ROLE_NOT_ALLOWED',      'CASH', 'SERVER', 'ERROR', 'DIALOG'),
       ('CASH_CLOSING_ROWS_LATE',     'CASH', 'SERVER', 'ERROR', 'DIALOG'),
       ('CASH_OPENING_AFTER_CLOSING', 'CASH', 'SERVER', 'ERROR', 'INLINE'),
       ('CASH_DAY_CLOSED',            'CASH', 'SERVER', 'ERROR', 'DIALOG'),
       ('CASH_COUNT_NOT_LATEST',      'CASH', 'SERVER', 'ERROR', 'DIALOG'),
       ('CASH_REASON_REQUIRED',       'CASH', 'SERVER', 'ERROR', 'INLINE'),
       ('CASH_DAY_NOT_CLOSABLE',      'CASH', 'SERVER', 'ERROR', 'INLINE'),
       ('CASH_ALREADY_CLOSED',        'CASH', 'SERVER', 'ERROR', 'DIALOG'),
       ('CASH_TAKE_OUT_TOO_MUCH',     'CASH', 'SERVER', 'ERROR', 'INLINE'),
       ('CASH_KIND_INVALID',          'CASH', 'SERVER', 'ERROR', 'INLINE')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
VALUES ('CASH_APPEND_ONLY', 'en', 'Not allowed', 'Cash entries, counts and closings are never changed or deleted. Correct a mistake with an opposite entry.'),
       ('CASH_CORRECTION_INVALID', 'en', NULL, 'Only an entry that is not itself a correction can be corrected, by its exact opposite.'),
       ('CASH_ALREADY_CORRECTED', 'en', NULL, 'This entry has already been corrected.'),
       ('CASH_ROLE_NOT_ALLOWED', 'en', 'Not allowed', 'Money taken to the bank or by the owner is recorded by an owner, admin or manager.'),
       ('CASH_CLOSING_ROWS_LATE', 'en', 'Not allowed', 'Money taken out at a closing is recorded only together with that closing.'),
       ('CASH_OPENING_AFTER_CLOSING', 'en', NULL, 'The opening money comes from yesterday''s count. Money put in later (from the safe, change from the bank) is "Money added", with a note.'),
       ('CASH_DAY_CLOSED', 'en', 'Day already closed', 'This branch is closed up to {{day}}. Bills and cash after that are counted in the next closing.'),
       ('CASH_COUNT_NOT_LATEST', 'en', 'Count again', 'Someone counted again, or another day was closed after this count. Count the drawer again.'),
       ('CASH_REASON_REQUIRED', 'en', NULL, 'The difference is more than ₹{{limit}}: say why.'),
       ('CASH_DAY_NOT_CLOSABLE', 'en', NULL, 'Only today or yesterday can be closed.'),
       ('CASH_ALREADY_CLOSED', 'en', 'Day already closed', '{{day}} was closed by {{by}} at {{at}}. Do not take out or bank the money again.'),
       ('CASH_TAKE_OUT_TOO_MUCH', 'en', NULL, 'That is more than was counted (₹{{counted}}).'),
       ('CASH_KIND_INVALID', 'en', NULL, 'This kind of entry goes the other way.')
ON CONFLICT (message_code, lang_code) DO NOTHING;

-- ============================================================================
-- Change history (D15): server messages and the "Change history" report (/s/change-history).
-- Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING.
-- ============================================================================

-- 1. Server messages
INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES
    ('HISTORY_APPEND_ONLY',      'CORE', 'SERVER', 'ERROR', 'DIALOG'),
    ('HISTORY_TRUNCATE_REFUSED', 'CORE', 'SERVER', 'ERROR', 'DIALOG'),
    ('AUDIT_TABLE_INVALID',      'CORE', 'SERVER', 'ERROR', 'INLINE')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
VALUES
    ('HISTORY_APPEND_ONLY',      'en', 'History can''t be changed', 'The change history is never edited or deleted.'),
    ('HISTORY_TRUNCATE_REFUSED', 'en', 'Not allowed', 'This table keeps a change history, so it can''t be emptied at once.'),
    ('AUDIT_TABLE_INVALID',      'en', NULL, 'Pick a table from the list.')
ON CONFLICT (message_code, lang_code) DO NOTHING;

-- 2. UI texts
CREATE TEMP TABLE tmp_audit_texts (code VARCHAR(100) PRIMARY KEY, caption TEXT NOT NULL) ON COMMIT DROP;

INSERT INTO tmp_audit_texts (code, caption) VALUES
    ('CHANGE_HISTORY_TITLE',     'Change history'),
    ('MENU_CHANGE_HISTORY_HINT', 'Who changed what, from which value to which'),
    ('AUDIT_TABLE',              'Table'),
    ('AUDIT_TABLE_HINT',         'Blank = all tables'),
    ('AUDIT_TABLE_PARTIES',      'Parties'),
    ('AUDIT_TABLE_USERS',        'Users'),
    ('AUDIT_TABLE_BRANCHES',     'Branches'),
    ('AUDIT_TABLE_PURITIES',     'Metal purities'),
    ('AUDIT_TABLE_UNITS',        'Units'),
    ('AUDIT_TABLE_TAX_RULES',    'Tax rules'),
    ('AUDIT_TABLE_SETTINGS',     'System settings'),
    ('AUDIT_RECORD',             'Record'),
    ('AUDIT_RECORD_HINT',        'The record''s ID, e.g. a party ID or a user''s login'),
    ('AUDIT_USER_ID',            'Changed by (login)'),
    ('AUDIT_USER_ID_HINT',       'Blank = everyone'),
    ('AUDIT_FROM_DATE',          'From'),
    ('AUDIT_FROM_DATE_HINT',     'Blank = 30 days before "To"'),
    ('AUDIT_TO_DATE',            'To'),
    ('AUDIT_TO_DATE_HINT',       'Blank = today'),
    ('AUDIT_LINE_ID',            'Line'),
    ('AUDIT_CHANGE_ID',          'Change no.'),
    ('AUDIT_CHANGED_AT',         'When (IST)'),
    ('AUDIT_USER_NAME',          'Changed by'),
    ('AUDIT_SYSTEM_USER',        'System'),
    ('AUDIT_BRANCH',             'Branch'),
    ('AUDIT_ACTION',             'What happened'),
    ('AUDIT_ACTION_CREATED',     'Created'),
    ('AUDIT_ACTION_CHANGED',     'Changed'),
    ('AUDIT_ACTION_DELETED',     'Deleted'),
    ('AUDIT_ACTION_HIDDEN',      'Changed (value hidden)'),
    ('AUDIT_ACTION_PASSWORD',    'Password changed or reset'),
    ('AUDIT_COLUMN',             'Field'),
    ('AUDIT_OLD_VALUE',          'Old value'),
    ('AUDIT_NEW_VALUE',          'New value'),
    ('AUDIT_DB_ROLE',            'Database login'),
    ('AUDIT_TX_ID',              'Transaction');

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
SELECT code, 'CORE', 'CLIENT', 'INFO', 'INLINE'
FROM tmp_audit_texts
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
SELECT code, 'en', NULL, caption FROM tmp_audit_texts
ON CONFLICT (message_code, lang_code) DO NOTHING;

DROP TABLE IF EXISTS tmp_audit_texts;

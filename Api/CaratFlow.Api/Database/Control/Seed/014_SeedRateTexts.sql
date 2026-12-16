-- ============================================================================
-- Daily rates master (/s/rate), rate history report (/s/rate-history) and the purity lookup:
-- server messages and UI texts. Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING.
-- ============================================================================

-- 1. Server messages
INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES
    ('VALUE_MUST_BE_POSITIVE', 'COMMON', 'SERVER', 'ERROR', 'INLINE'),
    ('DATE_RANGE_INVALID',     'COMMON', 'SERVER', 'ERROR', 'INLINE'),
    ('DATE_RANGE_TOO_LONG',    'COMMON', 'SERVER', 'ERROR', 'INLINE'),
    ('RATE_NOT_FOUND',         'CORE',   'SERVER', 'ERROR', 'TOAST'),
    ('RATE_ADD_ONLY',          'CORE',   'SERVER', 'ERROR', 'DIALOG'),
    ('RATE_BUY_ABOVE_SELL',    'CORE',   'SERVER', 'ERROR', 'INLINE'),
    ('RATE_BACKDATED',         'CORE',   'SERVER', 'ERROR', 'INLINE'),
    ('PURITY_NOT_FOUND',       'CORE',   'SERVER', 'ERROR', 'INLINE')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
VALUES
    ('VALUE_MUST_BE_POSITIVE', 'en', NULL, 'Must be more than 0.'),
    ('DATE_RANGE_INVALID',     'en', NULL, 'The "to" date is before the "from" date.'),
    ('DATE_RANGE_TOO_LONG',    'en', NULL, 'At most {{days}} days at a time.'),
    ('RATE_NOT_FOUND',         'en', NULL, 'This rate does not exist or belongs to another branch.'),
    ('RATE_ADD_ONLY',          'en', 'Rates can''t be changed', 'A saved rate is never edited or deleted. Enter a new rate to correct it.'),
    ('RATE_BUY_ABOVE_SELL',    'en', NULL, 'The buy rate is above the sell rate. Were the two swapped?'),
    ('RATE_BACKDATED',         'en', NULL, 'A rate can''t start in the past. Leave it blank for now.'),
    ('PURITY_NOT_FOUND',       'en', NULL, 'Pick an active purity.')
ON CONFLICT (message_code, lang_code) DO NOTHING;

-- 2. UI texts
CREATE TEMP TABLE tmp_rate_texts (code VARCHAR(100) PRIMARY KEY, caption TEXT NOT NULL) ON COMMIT DROP;

INSERT INTO tmp_rate_texts (code, caption) VALUES
    ('RATE_TITLE',             'Daily rates'),
    ('RATE_HISTORY_TITLE',     'Rate history'),
    ('RATE_ID',                'ID'),
    ('RATE_PURITY',            'Purity'),
    ('RATE_PURITY_CODE',       'Purity'),
    ('RATE_PURITY_NAME',       'Purity name'),
    ('RATE_METAL',             'Metal'),
    ('RATE_EFFECTIVE_FROM',    'Effective from'),
    ('RATE_EFFECTIVE_HINT',    'Blank = now. A later time schedules the rate.'),
    ('RATE_SELL',              'Sell rate'),
    ('RATE_BUY',               'Buy rate'),
    ('RATE_BUY_HINT',          'Old-metal purchase rate'),
    ('RATE_PER_GRAM',          '/g'),
    ('RATE_ALL_BRANCHES',      'All branches'),
    ('RATE_ALL_BRANCHES_HINT', 'Unticked: this branch only'),
    ('RATE_BRANCH',            'Branch'),
    ('RATE_CREATED_BY',        'Entered by'),
    ('RATE_CREATED_AT',        'Entered at'),
    ('RATE_SECTION_MAIN',      'Rate'),
    ('RATE_SECTION_ENTRY',     'Entry'),
    ('RATE_FROM_DATE',         'From'),
    ('RATE_FROM_DATE_HINT',    'Blank = 30 days before "To"'),
    ('RATE_TO_DATE',           'To'),
    ('RATE_TO_DATE_HINT',      'Blank = today'),
    ('PURITY_ID',              'ID'),
    ('PURITY_CODE',            'Code'),
    ('PURITY_NAME',            'Name'),
    ('PURITY_METAL',           'Metal'),
    ('PURITY_TOUCH',           'Touch %');

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
SELECT code, 'CORE', 'CLIENT', 'INFO', 'INLINE'
FROM tmp_rate_texts
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
SELECT code, 'en', NULL, caption FROM tmp_rate_texts
ON CONFLICT (message_code, lang_code) DO NOTHING;

DROP TABLE IF EXISTS tmp_rate_texts;

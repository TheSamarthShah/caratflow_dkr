-- ============================================================================
-- Texts for cf-lookup (search-as-you-type, F2 dialog), screen-part navigation
-- (F6 / Alt+n), and the dev form playground as a mini document template.
-- Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING. Placeholders use {{name}}.
-- ============================================================================

CREATE TEMP TABLE tmp_cf_lookup_texts (
    code         VARCHAR(100) PRIMARY KEY,
    module       VARCHAR(30)  NOT NULL,
    severity     VARCHAR(15)  NOT NULL,
    display_type VARCHAR(15)  NOT NULL,
    message_text TEXT         NOT NULL
) ON COMMIT DROP;

INSERT INTO tmp_cf_lookup_texts (code, module, severity, display_type, message_text)
VALUES
    -- @cf/ui: lookup
    ('LOOKUP_NOT_FOUND',      'COMMON',    'ERROR', 'INLINE', 'No match for "{{text}}". Pick one from the list, or press F2 to search.'),
    ('CF_LOOKUP_NEEDS',       'COMMON',    'INFO',  'INLINE', 'Select {{fields}} first.'),
    ('CF_LOOKUP_NO_MATCHES',  'COMMON',    'INFO',  'INLINE', 'No matches'),
    ('CF_LOOKUP_SEARCH',      'COMMON',    'INFO',  'INLINE', 'Search'),
    ('CF_LOOKUP_SEARCHING',   'COMMON',    'INFO',  'INLINE', 'Searching…'),
    ('CF_LOOKUP_SHOWING',     'COMMON',    'INFO',  'INLINE', 'Showing {{shown}} of {{total}}. Type more to narrow the list.'),
    ('CF_CLOSE',              'COMMON',    'INFO',  'INLINE', 'Close'),

    -- Screen-part navigation
    ('ACTION_NEXT_PART',      'COMMON',    'INFO',  'INLINE', 'Next part'),
    ('ACTION_PREV_PART',      'COMMON',    'INFO',  'INLINE', 'Previous part'),
    ('ACTION_GO_TO_PART',     'COMMON',    'INFO',  'INLINE', 'Go to part'),

    -- Party lookup columns
    ('PARTY_CODE',            'MASTERS',   'INFO',  'INLINE', 'Code'),
    ('PARTY_NAME',            'MASTERS',   'INFO',  'INLINE', 'Name'),
    ('PARTY_PHONE',           'MASTERS',   'INFO',  'INLINE', 'Phone'),
    ('PARTY_STATE',           'MASTERS',   'INFO',  'INLINE', 'State'),

    -- Jewellery tag: header fields filled by the party lookup
    ('TAG_PARTY_NAME',        'INVENTORY', 'INFO',  'INLINE', 'Supplier name'),
    ('TAG_PARTY_PHONE',       'INVENTORY', 'INFO',  'INLINE', 'Phone'),
    ('TAG_STATE_CODE',        'INVENTORY', 'INFO',  'INLINE', 'State code'),
    ('SECTION_PIECE',         'INVENTORY', 'INFO',  'INLINE', 'Piece'),

    -- Dev form playground
    ('DEV_DRAFT_FOUND',            'DEV', 'INFO',    'INLINE', 'An unsaved draft ({{mode}}) was found on this computer.'),
    ('DEV_DRAFT_RESTORE',          'DEV', 'INFO',    'INLINE', 'Restore'),
    ('DEV_DRAFT_DISCARD',          'DEV', 'INFO',    'INLINE', 'Discard'),
    ('DEV_ERROR_SUMMARY',          'DEV', 'INFO',    'INLINE', 'Please fix these before saving'),
    ('DEV_PART_KEYS',              'DEV', 'INFO',    'INLINE', 'Move between parts:'),
    ('DEV_SIMULATE_SERVER_ERRORS', 'DEV', 'INFO',    'INLINE', 'Simulate server errors'),
    ('DEV_STATE',                  'DEV', 'INFO',    'INLINE', 'Screen state'),
    ('DEV_TAG_NO_TAKEN',           'DEV', 'ERROR',   'INLINE', 'Simulated server check: this tag number is already used.'),
    ('DEV_HUID_IN_USE',            'DEV', 'ERROR',   'INLINE', 'Simulated server check: this HUID is already on another piece.'),
    ('DEV_SAVE_REJECTED',          'DEV', 'WARNING', 'BANNER', 'Simulated server answer: nothing was saved.');

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
SELECT code, module, 'CLIENT', severity, display_type
FROM tmp_cf_lookup_texts
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
SELECT code, 'en', NULL, message_text
FROM tmp_cf_lookup_texts
ON CONFLICT (message_code, lang_code) DO NOTHING;

DROP TABLE IF EXISTS tmp_cf_lookup_texts;

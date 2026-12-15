-- ============================================================================
-- UI texts for @cf/ui (editors, cf-form), the jewellery tag fields, modes,
-- screen actions and the dev form playground.
-- Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING. Placeholders use {{name}}.
-- Each code is listed ONCE in a temp table, then copied into both tables.
-- ============================================================================

CREATE TEMP TABLE tmp_cf_ui_texts (
    code         VARCHAR(100) PRIMARY KEY,
    module       VARCHAR(30)  NOT NULL,
    severity     VARCHAR(15)  NOT NULL,
    display_type VARCHAR(15)  NOT NULL,
    message_text TEXT         NOT NULL
) ON COMMIT DROP;

INSERT INTO tmp_cf_ui_texts (code, module, severity, display_type, message_text)
VALUES
    -- @cf/ui library captions
    ('CF_SHOW_SECRET',       'COMMON',    'INFO',  'INLINE', 'Show'),
    ('CF_HIDE_SECRET',       'COMMON',    'INFO',  'INLINE', 'Hide'),
    ('CF_OPEN_LOOKUP',       'COMMON',    'INFO',  'INLINE', 'Search (F2)'),
    ('CF_NONE',              'COMMON',    'INFO',  'INLINE', '(None)'),
    ('CF_YES',               'COMMON',    'INFO',  'INLINE', 'Yes'),
    ('CF_NO',                'COMMON',    'INFO',  'INLINE', 'No'),
    ('CF_AI_FILLED',         'COMMON',    'INFO',  'INLINE', 'Filled by AI: check and confirm'),
    ('CF_SCALE_FILLED',      'COMMON',    'INFO',  'INLINE', 'Read from the scale: confirm'),
    ('CF_BARCODE_FILLED',    'COMMON',    'INFO',  'INLINE', 'Read from a barcode: confirm'),
    ('CF_DATE_PLACEHOLDER',  'COMMON',    'INFO',  'INLINE', 'DD/MM/YYYY'),
    ('CF_TIME',              'COMMON',    'INFO',  'INLINE', 'Time'),

    -- Modes and screen actions
    ('MODE_ADD',             'COMMON',    'INFO',  'INLINE', 'Add'),
    ('MODE_EDIT',            'COMMON',    'INFO',  'INLINE', 'Edit'),
    ('MODE_COPY',            'COMMON',    'INFO',  'INLINE', 'Copy'),
    ('MODE_DETAIL',          'COMMON',    'INFO',  'INLINE', 'View'),
    ('ACTION_SAVE',          'COMMON',    'INFO',  'INLINE', 'Save'),
    ('ACTION_CANCEL',        'COMMON',    'INFO',  'INLINE', 'Cancel'),

    -- Jewellery tag: sections and fields
    ('SECTION_TAG',          'INVENTORY', 'INFO',  'INLINE', 'Tag'),
    ('SECTION_WEIGHTS',      'INVENTORY', 'INFO',  'INLINE', 'Weights and purity'),
    ('SECTION_DETAILS',      'INVENTORY', 'INFO',  'INLINE', 'Details'),
    ('TAG_ID',               'INVENTORY', 'INFO',  'INLINE', 'ID'),
    ('TAG_NO',               'INVENTORY', 'INFO',  'INLINE', 'Tag no.'),
    ('TAG_DATE',             'INVENTORY', 'INFO',  'INLINE', 'Tag date'),
    ('TAG_CATEGORY',         'INVENTORY', 'INFO',  'INLINE', 'Category'),
    ('TAG_CATEGORY_GOLD',    'INVENTORY', 'INFO',  'INLINE', 'Gold'),
    ('TAG_CATEGORY_SILVER',  'INVENTORY', 'INFO',  'INLINE', 'Silver'),
    ('TAG_CATEGORY_DIAMOND', 'INVENTORY', 'INFO',  'INLINE', 'Diamond'),
    ('TAG_PARTY_ID',         'INVENTORY', 'INFO',  'INLINE', 'Party ID'),
    ('TAG_PARTY',            'INVENTORY', 'INFO',  'INLINE', 'Supplier'),
    ('TAG_PARTY_HINT',       'INVENTORY', 'INFO',  'INLINE', 'Press F2 to search'),
    ('TAG_GROSS_WT',         'INVENTORY', 'INFO',  'INLINE', 'Gross wt (g)'),
    ('TAG_STONE_WT',         'INVENTORY', 'INFO',  'INLINE', 'Stone wt (g)'),
    ('TAG_NET_WT',           'INVENTORY', 'INFO',  'INLINE', 'Net wt (g)'),
    ('TAG_PURITY',           'INVENTORY', 'INFO',  'INLINE', 'Purity'),
    ('TAG_PURITY_999',       'INVENTORY', 'INFO',  'INLINE', '24K (999)'),
    ('TAG_PURITY_916',       'INVENTORY', 'INFO',  'INLINE', '22K (916)'),
    ('TAG_PURITY_750',       'INVENTORY', 'INFO',  'INLINE', '18K (750)'),
    ('TAG_PURITY_585',       'INVENTORY', 'INFO',  'INLINE', '14K (585)'),
    ('TAG_FINE_WT',          'INVENTORY', 'INFO',  'INLINE', 'Fine wt (g)'),
    ('TAG_HUID',             'INVENTORY', 'INFO',  'INLINE', 'HUID'),
    ('TAG_HUID_HINT',        'INVENTORY', 'INFO',  'INLINE', '6 letters/digits, required for hallmarked purities'),
    ('TAG_STONE_TYPES',      'INVENTORY', 'INFO',  'INLINE', 'Stones'),
    ('TAG_STONE_DIAMOND',    'INVENTORY', 'INFO',  'INLINE', 'Diamond'),
    ('TAG_STONE_RUBY',       'INVENTORY', 'INFO',  'INLINE', 'Ruby'),
    ('TAG_STONE_EMERALD',    'INVENTORY', 'INFO',  'INLINE', 'Emerald'),
    ('TAG_STONE_CZ',         'INVENTORY', 'INFO',  'INLINE', 'CZ'),
    ('TAG_COST_CODE',        'INVENTORY', 'INFO',  'INLINE', 'Cost code'),
    ('TAG_RECEIVED_AT',      'INVENTORY', 'INFO',  'INLINE', 'Received at'),
    ('TAG_REMARKS',          'INVENTORY', 'INFO',  'INLINE', 'Remarks'),
    ('TAG_UPDATED_AT',       'INVENTORY', 'INFO',  'INLINE', 'Last changed'),
    ('HUID_INVALID',         'INVENTORY', 'ERROR', 'INLINE', 'HUID must be 6 letters or digits (A-Z, 0-9).'),

    -- Dev form playground (/dev/form-playground, dev builds only)
    ('DEV_FORM_PLAYGROUND',  'DEV',       'INFO',  'INLINE', 'Form playground'),
    ('DEV_MODE',             'DEV',       'INFO',  'INLINE', 'Mode'),
    ('DEV_AI_FILL',          'DEV',       'INFO',  'INLINE', 'Simulate AI fill'),
    ('DEV_SCALE_READ',       'DEV',       'INFO',  'INLINE', 'Simulate scale reading'),
    ('DEV_DEBUG',            'DEV',       'INFO',  'INLINE', 'Debug: form value'),
    ('DEV_MODIFIED',         'DEV',       'INFO',  'INLINE', 'Modified fields'),
    ('DEV_PARTY_LOOKUP',     'DEV',       'INFO',  'INLINE', 'Select supplier'),
    ('DEV_SEARCH',           'DEV',       'INFO',  'INLINE', 'Search name or city'),
    ('DEV_NO_MATCHES',       'DEV',       'INFO',  'INLINE', 'No matches'),
    ('DEV_CLOSE',            'DEV',       'INFO',  'INLINE', 'Close'),
    ('DEV_GROSS_WT_LIMIT',   'DEV',       'ERROR', 'INLINE', 'Simulated server check: gross weight above {{max}} g is not allowed.');

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
SELECT code, module, 'CLIENT', severity, display_type
FROM tmp_cf_ui_texts
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
SELECT code, 'en', NULL, message_text
FROM tmp_cf_ui_texts
ON CONFLICT (message_code, lang_code) DO NOTHING;

DROP TABLE IF EXISTS tmp_cf_ui_texts;

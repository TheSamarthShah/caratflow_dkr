-- ============================================================================
-- Stock (migration 110): purity / item category / stone type masters, tag entry, stock list.
-- Server messages and UI texts. Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING.
-- ============================================================================

-- 1. Server messages
INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES
    ('MASTER_CODE_EXISTS',          'CORE',      'SERVER', 'ERROR',   'INLINE'),
    ('MASTER_NOT_FOUND',            'CORE',      'SERVER', 'ERROR',   'TOAST'),
    ('PURITY_IN_USE',               'CORE',      'SERVER', 'ERROR',   'INLINE'),
    ('CATEGORY_IN_USE',             'INVENTORY', 'SERVER', 'ERROR',   'INLINE'),
    ('TAG_PREFIX_INVALID',          'INVENTORY', 'SERVER', 'ERROR',   'INLINE'),
    ('MAKING_INCOMPLETE',           'INVENTORY', 'SERVER', 'ERROR',   'INLINE'),
    ('PERCENT_TOO_HIGH',            'COMMON',    'SERVER', 'ERROR',   'INLINE'),
    ('TAG_NOT_FOUND',               'INVENTORY', 'SERVER', 'ERROR',   'TOAST'),
    ('TAG_NOT_EDITABLE',            'INVENTORY', 'SERVER', 'ERROR',   'DIALOG'),
    ('WEIGHT_MISMATCH',             'INVENTORY', 'SERVER', 'ERROR',   'INLINE'),
    ('NET_WEIGHT_NOT_POSITIVE',     'INVENTORY', 'SERVER', 'ERROR',   'INLINE'),
    ('STONE_AMOUNT_MISMATCH',       'INVENTORY', 'SERVER', 'ERROR',   'INLINE'),
    ('HUID_DUPLICATE',              'INVENTORY', 'SERVER', 'ERROR',   'INLINE'),
    ('HUID_MISSING',                'INVENTORY', 'SERVER', 'WARNING', 'BANNER'),
    ('PURITY_METAL_MISMATCH',       'INVENTORY', 'SERVER', 'ERROR',   'INLINE'),
    ('CATEGORY_NOT_FOUND',          'INVENTORY', 'SERVER', 'ERROR',   'INLINE'),
    ('STONE_TYPE_NOT_FOUND',        'INVENTORY', 'SERVER', 'ERROR',   'INLINE'),
    ('SUPPLIER_NOT_FOUND',          'INVENTORY', 'SERVER', 'ERROR',   'INLINE'),
    ('REMOVE_REASON_REQUIRED',      'INVENTORY', 'BOTH',   'ERROR',   'INLINE'),
    ('TRANSFER_BRANCH_INVALID',     'INVENTORY', 'BOTH',   'ERROR',   'INLINE'),
    ('TAG_NOT_AVAILABLE',           'INVENTORY', 'SERVER', 'ERROR',   'DIALOG'),
    ('STOCK_MOVEMENT_APPEND_ONLY',  'INVENTORY', 'SERVER', 'ERROR',   'DIALOG'),
    ('TAG_STONE_TOTAL_MISMATCH',    'INVENTORY', 'SERVER', 'ERROR',   'INLINE'),
    ('TAG_SAVED',                   'INVENTORY', 'CLIENT', 'SUCCESS', 'TOAST')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
VALUES
    ('MASTER_CODE_EXISTS',          'en', NULL, 'Code {{code}} is already used.'),
    ('MASTER_NOT_FOUND',            'en', NULL, 'This record no longer exists. Reload the list.'),
    ('PURITY_IN_USE',               'en', NULL, 'Tags already use this purity: touch and metal can''t change. Add a new purity instead.'),
    ('CATEGORY_IN_USE',             'en', NULL, 'Tags already use this category: its metal can''t change.'),
    ('TAG_PREFIX_INVALID',          'en', NULL, '1 to 6 capital letters, e.g. RG.'),
    ('MAKING_INCOMPLETE',           'en', NULL, 'Give both the making type and its value, or neither.'),
    ('PERCENT_TOO_HIGH',            'en', NULL, 'At most 100%.'),
    ('TAG_NOT_FOUND',               'en', NULL, 'This tag doesn''t exist in this branch.'),
    ('TAG_NOT_EDITABLE',            'en', 'Tag can''t be changed', 'This tag is sold or removed. Its record stays as it is.'),
    ('WEIGHT_MISMATCH',             'en', NULL, 'The server calculates {{expected}}. Reload the screen and try again.'),
    ('NET_WEIGHT_NOT_POSITIVE',     'en', NULL, 'Gross weight must be more than the stone weight.'),
    ('STONE_AMOUNT_MISMATCH',       'en', NULL, 'Weight × rate is {{expected}}.'),
    ('HUID_DUPLICATE',              'en', NULL, 'This HUID is already on a piece in stock: {{tagNo}}.'),
    ('HUID_MISSING',                'en', NULL, 'Tag {{tagNo}} was saved without a HUID.'),
    ('PURITY_METAL_MISMATCH',       'en', NULL, 'Pick a {{metal}} purity for this category.'),
    ('CATEGORY_NOT_FOUND',          'en', NULL, 'Pick an active category.'),
    ('STONE_TYPE_NOT_FOUND',        'en', NULL, 'Pick an active stone type.'),
    ('SUPPLIER_NOT_FOUND',          'en', NULL, 'Pick an active supplier of this branch.'),
    ('REMOVE_REASON_REQUIRED',      'en', NULL, 'Say why the piece is removed.'),
    ('TRANSFER_BRANCH_INVALID',     'en', NULL, 'Pick another active branch.'),
    ('TAG_NOT_AVAILABLE',           'en', 'Not in stock', 'Tag {{tagNo}} is no longer in stock. Another counter may just have sold it.'),
    ('STOCK_MOVEMENT_APPEND_ONLY',  'en', 'Not allowed', 'Stock movements are a permanent record: they are never changed or deleted.'),
    ('TAG_STONE_TOTAL_MISMATCH',    'en', NULL, 'Stone weight doesn''t match the stone lines. Reload the screen and try again.'),
    ('TAG_SAVED',                   'en', NULL, 'Tag {{tagNo}} saved.')
ON CONFLICT (message_code, lang_code) DO NOTHING;

-- 2. UI texts
CREATE TEMP TABLE tmp_stock_texts (code VARCHAR(100) PRIMARY KEY, caption TEXT NOT NULL) ON COMMIT DROP;

INSERT INTO tmp_stock_texts (code, caption) VALUES
    -- shared
    ('UNIT_CARAT',                  'ct'),
    ('UNIT_GRAM',                   'g'),
    ('UNIT_PERCENT',                '%'),
    ('METAL_GOLD',                  'Gold'),
    ('METAL_SILVER',                'Silver'),
    ('METAL_PLATINUM',              'Platinum'),
    ('MAKING_PER_GRAM',             'Per gram'),
    ('MAKING_PERCENT',              'Percent of metal'),
    ('MAKING_FIXED',                'Fixed per piece'),
    -- purity master
    ('PURITY_TITLE',                'Purities'),
    ('PURITY_SECTION_MAIN',         'Purity'),
    ('PURITY_CODE_HINT',            'E.g. 22K, 916, S925. Fixed once saved.'),
    ('PURITY_TOUCH_HINT',           'Fine metal per 100 g. Locked once a tag uses it.'),
    ('PURITY_FINE_REFERENCE',       'Fine reference'),
    ('PURITY_FINE_REFERENCE_HINT',  'The pure metal (24K, 999) that fine weight is counted in'),
    ('PURITY_IS_ACTIVE',            'Active'),
    -- item category master
    ('CATEGORY_TITLE',              'Item categories'),
    ('CATEGORY_SECTION_MAIN',       'Category'),
    ('CATEGORY_SECTION_MAKING',     'Default making'),
    ('CATEGORY_ID',                 'ID'),
    ('CATEGORY_CODE',               'Code'),
    ('CATEGORY_NAME',               'Name'),
    ('CATEGORY_METAL',              'Metal'),
    ('CATEGORY_TAG_PREFIX',         'Tag prefix'),
    ('CATEGORY_TAG_PREFIX_HINT',    'Tag numbers start with it: RG00001'),
    ('CATEGORY_MAKING_TYPE',        'Making type'),
    ('CATEGORY_MAKING_VALUE',       'Making value'),
    ('CATEGORY_MAKING_VALUE_HINT',  'Copied to each new tag; the tag can change it'),
    ('CATEGORY_IS_ACTIVE',          'Active'),
    -- stone type master
    ('STONE_TYPE_TITLE',            'Stone types'),
    ('STONE_TYPE_SECTION_MAIN',     'Stone type'),
    ('STONE_TYPE_ID',               'ID'),
    ('STONE_TYPE_CODE',             'Code'),
    ('STONE_TYPE_NAME',             'Name'),
    ('STONE_TYPE_UNIT',             'Weighed in'),
    ('STONE_TYPE_RATE',             'Default rate'),
    ('STONE_TYPE_RATE_HINT',        'Per carat or gram. Blank = amount typed per line.'),
    ('STONE_TYPE_IS_ACTIVE',        'Active'),
    -- tag entry
    ('TAG_TITLE',                   'Tag'),
    ('TAG_NEW',                     'New tag'),
    ('TAG_SAVE_NEXT',               'Save and next'),
    ('TAG_LAST_SAVED',              'Last saved: {{tagNo}}'),
    ('TAG_SECTION_PIECE',           'Piece'),
    ('TAG_SECTION_DETAILS',         'Making and source'),
    ('TAG_METAL',                   'Metal'),
    ('TAG_PURITY_HINT',             'Purities of the category''s metal'),
    ('TAG_TOUCH',                   'Touch'),
    ('TAG_MAKING_TYPE',             'Making type'),
    ('TAG_MAKING_VALUE',            'Making'),
    ('TAG_SUPPLIER',                'Supplier'),
    ('TAG_COST',                    'Cost'),
    ('TAG_RECEIVED_ON',             'Received on'),
    ('TAG_STATUS',                  'Status'),
    ('TAG_STATUS_IN_STOCK',         'In stock'),
    ('TAG_STATUS_SOLD',             'Sold'),
    ('TAG_STATUS_REMOVED',          'Removed'),
    ('TAG_STONES',                  'Stones'),
    ('TAG_STONES_HINT',             '1 ct = 0.2 g, rounded per line'),
    ('TAG_STONE_ID',                'ID'),
    ('TAG_STONE_NO',                'Stone {{n}}'),
    ('TAG_STONE_TYPE',              'Stone'),
    ('TAG_STONE_PIECES',            'Pcs'),
    ('TAG_STONE_WEIGHT',            'Weight'),
    ('TAG_STONE_UNIT',              'Unit'),
    ('TAG_STONE_GRAMS',             'Grams'),
    ('TAG_STONE_RATE',              'Rate'),
    ('TAG_STONE_AMOUNT',            'Amount'),
    ('TAG_HUIDS',                   'HUID'),
    ('TAG_HUID_ID',                 'ID'),
    ('TAG_HUID_NO',                 'HUID {{n}}'),
    ('TAG_MOVE_TITLE',              'Remove or transfer'),
    ('TAG_REMOVE',                  'Remove from stock'),
    ('TAG_REMOVE_REASON',           'Reason'),
    ('TAG_REMOVE_REASON_HINT',      'Needed to remove: e.g. sent for melting'),
    ('TAG_TRANSFER',                'Transfer'),
    ('TAG_TRANSFER_TO',             'To branch'),
    ('TAG_MOVEMENTS',               'Movements'),
    ('TAG_MOVEMENT_TYPE',           'Movement'),
    ('TAG_MOVEMENT_BRANCH',         'Branch'),
    ('TAG_MOVEMENT_BY',             'By'),
    ('MOVEMENT_ENTRY',              'Entry'),
    ('MOVEMENT_ADJUST',             'Weight change'),
    ('MOVEMENT_TRANSFER',           'Transfer'),
    ('MOVEMENT_REMOVE',             'Removal'),
    ('MOVEMENT_SALE',               'Sale'),
    -- stock list
    ('STOCK_TITLE',                 'Stock'),
    ('STOCK_RELOAD',                'Reload'),
    ('STOCK_PIECES',                '{{n}} pcs'),
    ('STOCK_EMPTY',                 'No tags match.'),
    -- menu
    ('MENU_GROUP_STOCK',            'Stock'),
    ('MENU_STOCK_HINT',             'Tags in this branch, with totals per purity'),
    ('MENU_TAG_HINT',               'Weigh and tag a new piece'),
    ('MENU_PURITY_HINT',            'Karat and touch of each metal'),
    ('MENU_CATEGORY_HINT',          'Rings, chains, … with tag prefix and making'),
    ('MENU_STONE_TYPE_HINT',        'Diamonds, stones and beads'),
    -- change history report
    ('AUDIT_TABLE_ITEM_CATEGORIES', 'Item categories'),
    ('AUDIT_TABLE_STONE_TYPES',     'Stone types'),
    ('AUDIT_TABLE_TAGS',            'Tags'),
    ('AUDIT_TABLE_TAG_STONES',      'Tag stones'),
    ('AUDIT_TABLE_TAG_HUIDS',       'Tag HUIDs');

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
SELECT code, 'INVENTORY', 'CLIENT', 'INFO', 'INLINE'
FROM tmp_stock_texts
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
SELECT code, 'en', NULL, caption FROM tmp_stock_texts
ON CONFLICT (message_code, lang_code) DO NOTHING;

DROP TABLE IF EXISTS tmp_stock_texts;

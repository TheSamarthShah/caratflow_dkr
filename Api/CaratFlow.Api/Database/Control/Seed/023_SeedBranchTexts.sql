-- ============================================================================
-- Branch master (/s/branch), the seller details a posted bill needs (client migration 113, D18) and the
-- posted bills list (/sales/bills). Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING.
-- ============================================================================

-- 1. Server messages.
INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES
    ('SHOP_DETAILS_MISSING',    'SALES', 'SERVER', 'ERROR', 'DIALOG'),
    ('BRANCH_INACTIVE',         'SALES', 'SERVER', 'ERROR', 'DIALOG'),
    ('BRANCH_CODE_EXISTS',      'CORE',  'SERVER', 'ERROR', 'INLINE'),
    ('INVOICE_PREFIX_INVALID',  'CORE',  'SERVER', 'ERROR', 'INLINE'),
    ('INVOICE_PREFIX_EXISTS',   'CORE',  'SERVER', 'ERROR', 'INLINE'),
    ('INVOICE_PREFIX_LOCKED',   'CORE',  'SERVER', 'ERROR', 'INLINE'),
    ('PINCODE_INVALID',         'CORE',  'SERVER', 'ERROR', 'INLINE'),
    ('BRANCH_DEFAULT_ACTIVE',   'CORE',  'SERVER', 'ERROR', 'INLINE'),
    ('BRANCH_HAS_STOCK',        'CORE',  'SERVER', 'ERROR', 'INLINE'),
    ('BRANCH_HAS_DRAFTS',       'CORE',  'SERVER', 'ERROR', 'INLINE'),
    ('BRANCH_HAS_USERS',        'CORE',  'SERVER', 'ERROR', 'INLINE'),
    ('INVOICE_NUMBER_TOO_LONG', 'SALES', 'SERVER', 'ERROR', 'INLINE')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
VALUES
    ('SHOP_DETAILS_MISSING',    'en', 'Shop details missing', 'Bills of {{branch}} can''t be posted: {{missing}} missing. Ask the owner or an admin to complete the branch under Masters > Branches.'),
    ('BRANCH_INACTIVE',         'en', 'Branch closed', 'Branch {{branch}} is no longer active. Sign in to another branch.'),
    ('BRANCH_CODE_EXISTS',      'en', NULL, 'Another branch already has the code {{code}}.'),
    ('INVOICE_PREFIX_INVALID',  'en', NULL, 'Use 1 to 4 capital letters, e.g. MAIN.'),
    ('INVOICE_PREFIX_EXISTS',   'en', NULL, 'Another branch already uses the prefix {{prefix}}.'),
    ('INVOICE_PREFIX_LOCKED',   'en', NULL, 'This branch has posted bills in the financial year {{year}}, so its invoice numbers keep this prefix until next April.'),
    ('PINCODE_INVALID',         'en', NULL, 'Enter the 6-digit PIN code.'),
    ('BRANCH_DEFAULT_ACTIVE',   'en', NULL, 'The main branch can''t be deactivated.'),
    ('BRANCH_HAS_STOCK',        'en', NULL, '{{count}} piece(s) are in stock at this branch. Transfer or remove them first.'),
    ('BRANCH_HAS_DRAFTS',       'en', NULL, 'This branch has {{count}} held bill(s). Post or delete them first.'),
    ('BRANCH_HAS_USERS',        'en', NULL, '{{count}} active user(s) have this as their home branch ({{users}}). Move them to another branch first.'),
    ('INVOICE_NUMBER_TOO_LONG', 'en', NULL, 'A bill number ends in at most 6 digits, e.g. 123 or MAIN/2627/000123.')
ON CONFLICT (message_code, lang_code) DO NOTHING;

-- 2. UI texts.
CREATE TEMP TABLE tmp_branch_texts (code VARCHAR(100) PRIMARY KEY, caption TEXT NOT NULL) ON COMMIT DROP;

INSERT INTO tmp_branch_texts (code, caption) VALUES
    ('BRANCH_TITLE',            'Branches'),
    ('MENU_BRANCH_HINT',        'Shop name, address, GSTIN and invoice prefix'),
    ('BRANCH_CODE_HINT',        'Can''t be changed after saving'),
    ('BRANCH_NAME_HINT',        'Short name for menus and the top bar'),
    ('BRANCH_LEGAL_NAME',       'Legal name'),
    ('BRANCH_LEGAL_NAME_HINT',  'Exactly as on the GST registration; printed on bills'),
    ('BRANCH_GSTIN',            'GSTIN'),
    ('BRANCH_BIS_LICENSE',      'BIS licence no.'),
    ('BRANCH_PHONE',            'Phone'),
    ('BRANCH_ADDRESS',          'Address'),
    ('BRANCH_PINCODE',          'PIN code'),
    ('BRANCH_STATE_CODE',       'State'),
    ('BRANCH_STATE_HINT',       'Chosen when the branch is added; decides CGST + SGST or IGST'),
    ('BRANCH_INVOICE_PREFIX',   'Invoice prefix'),
    ('BRANCH_PREFIX_HINT',      '1 to 4 capital letters; fixed for the year once a bill is posted'),
    ('BRANCH_IS_DEFAULT',       'Main branch'),
    ('BRANCH_IS_ACTIVE',        'Active'),
    ('BRANCH_SECTION_MAIN',     'Branch'),
    ('BRANCH_SECTION_ADDRESS',  'Address'),
    ('BRANCH_SECTION_TAX',      'GST and invoices'),
    -- Posted bills list
    ('BILLS_TITLE',             'Posted bills'),
    ('MENU_BILLS_HINT',         'Find a bill, count the cash drawer'),
    ('BILLS_FROM',              'From'),
    ('BILLS_TO',                'To'),
    ('BILLS_NUMBER',            'Bill no.'),
    ('BILLS_NUMBER_HINT',       'e.g. 123 or MAIN/2627/000123'),
    ('BILLS_CUSTOMER',          'Customer'),
    ('BILLS_PHONE',             'Phone'),
    ('BILLS_STATUS',            'Status'),
    ('BILLS_STATUS_POSTED',     'Posted'),
    ('BILLS_STATUS_VOID',       'Void'),
    ('BILLS_TAG',               'Tag no.'),
    ('BILLS_HUID',              'HUID'),
    ('BILLS_ALL_DATES',         'Bill no., tag or HUID given: all dates are searched'),
    ('BILLS_DATE',              'Date'),
    ('BILLS_ITEMS',             'Items'),
    ('BILLS_NET',               'Net payable'),
    ('BILLS_MODES',             'Paid by'),
    ('BILLS_POSTED_BY',         'Posted by'),
    ('BILLS_SEARCH',            'Search'),
    ('BILLS_CLEAR',             'Clear filters'),
    ('BILLS_SUMS_NOTE',         'Posted bills only, over every page; void bills are not counted'),
    ('BILLS_COUNT',             'Bills'),
    ('BILLS_EMPTY',             'No bills match.'),
    ('BILLS_RELOAD',            'Reload');

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
SELECT code, 'CORE', 'CLIENT', 'INFO', 'INLINE' FROM tmp_branch_texts
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
SELECT code, 'en', NULL, caption FROM tmp_branch_texts
ON CONFLICT (message_code, lang_code) DO NOTHING;

DROP TABLE IF EXISTS tmp_branch_texts;

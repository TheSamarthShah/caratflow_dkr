-- ============================================================================
-- Estimates (D19, client migration 118): server messages, the counter, the estimate page and list, the print.
-- English only for now. Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING.
-- ============================================================================

-- 1. Server messages
INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES ('ESTIMATE_APPEND_ONLY',           'SALES', 'SERVER', 'ERROR', 'DIALOG'),
       ('ESTIMATE_ALREADY_SAVED',         'SALES', 'SERVER', 'ERROR', 'DIALOG'),
       ('ESTIMATE_INCOMPLETE',            'SALES', 'SERVER', 'ERROR', 'DIALOG'),
       ('ESTIMATE_PRICE_CHANGED',         'SALES', 'SERVER', 'ERROR', 'DIALOG'),
       ('ESTIMATE_SHOP_DETAILS_MISSING',  'SALES', 'SERVER', 'ERROR', 'DIALOG'),
       ('ESTIMATE_SERIES_FULL',           'SALES', 'SERVER', 'ERROR', 'DIALOG'),
       ('ESTIMATE_SAVE_KEY_OTHER_BRANCH', 'SALES', 'SERVER', 'ERROR', 'DIALOG'),
       ('ESTIMATE_NOT_FOUND',             'SALES', 'SERVER', 'ERROR', 'DIALOG'),
       ('ESTIMATE_NUMBER_TOO_LONG',       'SALES', 'SERVER', 'ERROR', 'INLINE')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
VALUES ('ESTIMATE_APPEND_ONLY', 'en', 'Not allowed', 'An estimate is never changed or deleted. Make a new estimate for a new offer.'),
       ('ESTIMATE_ALREADY_SAVED', 'en', 'Not allowed', 'This estimate is already saved: nothing can be added to it.'),
       ('ESTIMATE_INCOMPLETE', 'en', 'Estimate not saved', 'The estimate''s totals don''t match its items. Nothing was saved. Try again.'),
       ('ESTIMATE_PRICE_CHANGED', 'en', 'Price changed',
        'A rate or GST changed. It was ₹{{oldNet}}, now ₹{{newNet}}. No estimate was saved. Show the customer the new price, then save again.'),
       ('ESTIMATE_SHOP_DETAILS_MISSING', 'en', 'Shop details missing',
        'Estimates of {{branch}} can''t be saved: {{missing}} missing. Ask the owner or an admin to complete the branch under Masters > Branches.'),
       ('ESTIMATE_SERIES_FULL', 'en', 'No estimate number left', 'Branch {{branch}} has used all its estimate numbers of this financial year.'),
       ('ESTIMATE_SAVE_KEY_OTHER_BRANCH', 'en', 'Estimate not saved', 'This estimate was saved in another branch. Start a new bill here.'),
       ('ESTIMATE_NOT_FOUND', 'en', 'Estimate not found', 'The estimate this bill was made from is not in this branch. Start a new bill.'),
       ('ESTIMATE_NUMBER_TOO_LONG', 'en', NULL, 'An estimate number ends in at most 6 digits, e.g. 123 or MAIN/E2627/000123.')
ON CONFLICT (message_code, lang_code) DO NOTHING;

-- 2. The prefix is fixed by the first estimate of the year too. 023 inserts the old texts with DO NOTHING, so the new ones
--    need an UPDATE. It changes only the old seed text: a text the owner edited is left alone.
UPDATE core.app_message_translations
SET message_text = 'This branch has posted bills or estimates in the financial year {{year}}, so its numbers keep this prefix until next April.'
WHERE message_code = 'INVOICE_PREFIX_LOCKED' AND lang_code = 'en'
  AND message_text = 'This branch has posted bills in the financial year {{year}}, so its invoice numbers keep this prefix until next April.';
UPDATE core.app_message_translations
SET message_text = '1 to 4 capital letters; fixed for the year once a bill is posted or an estimate saved'
WHERE message_code = 'BRANCH_PREFIX_HINT' AND lang_code = 'en'
  AND message_text = '1 to 4 capital letters; fixed for the year once a bill is posted';

-- 3. Toasts of the estimate page and the counter's notice
INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES ('ESTIMATE_PRINT_NOT_ALLOWED', 'SALES', 'CLIENT', 'WARNING', 'TOAST'),
       ('ESTIMATE_PRINT_FAILED',      'SALES', 'CLIENT', 'ERROR',   'TOAST')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
VALUES ('ESTIMATE_PRINT_NOT_ALLOWED', 'en', NULL, 'You may look at estimates, but not print them. Ask a cashier or the manager.'),
       ('ESTIMATE_PRINT_FAILED', 'en', NULL, 'The estimate could not be printed. Press Print again.')
ON CONFLICT (message_code, lang_code) DO NOTHING;

-- 4. Captions and texts of the screens
CREATE TEMP TABLE tmp_estimate_texts (code VARCHAR(100) PRIMARY KEY, caption TEXT NOT NULL) ON COMMIT DROP;

INSERT INTO tmp_estimate_texts (code, caption) VALUES
    -- the counter
    ('BILL_SAVE_ESTIMATE',              'Save as estimate'),
    ('BILL_FROM_ESTIMATE',              'From estimate {{no}}'),
    ('BILL_CUST_PHONE_HINT',            'So the shop can call back'),
    ('BILL_LEAVE_ESTIMATE',             'This estimate may still be saved. Look in the estimates before you make it again.'),
    ('ESTIMATE_SAVED',                  'Estimate {{no}} is saved.'),
    ('ESTIMATE_UNKNOWN_TITLE',          'This estimate may have been saved'),
    ('ESTIMATE_UNKNOWN',                'No answer from the server. Try again: an estimate is never saved twice.'),
    -- a bill made from an estimate
    ('ESTIMATE_BILL_FROM',              'From estimate {{no}} of {{date}}'),
    ('ESTIMATE_OLD_TOTAL',              'The estimate said ₹{{old}}.'),
    ('ESTIMATE_OLD_NEW_TOTAL',          'The estimate said ₹{{old}}. At today''s rate this bill is ₹{{now}}.'),
    ('ESTIMATE_LEFT_OUT_SOLD',          '{{tagNo}} is left out: sold on bill {{no}}.'),
    ('ESTIMATE_LEFT_OUT_SOLD_ELSEWHERE', '{{tagNo}} is left out: it is sold.'),
    ('ESTIMATE_LEFT_OUT_REMOVED',       '{{tagNo}} is left out: it was removed from stock.'),
    ('ESTIMATE_LEFT_OUT_OTHER_BRANCH',  '{{tagNo}} is left out: it is in another branch now.'),
    ('ESTIMATE_PIECE_CHANGED',          '{{tagNo}} changed since the estimate: {{what}}.'),
    ('ESTIMATE_CHANGE_WEIGHT',          'weight'),
    ('ESTIMATE_CHANGE_PURITY',          'purity'),
    ('ESTIMATE_CHANGE_MAKING',          'making'),
    ('ESTIMATE_CHANGE_STONES',          'stones'),
    ('ESTIMATE_EXPIRED_ON',             'The estimate was valid until {{date}}.'),
    ('ESTIMATE_PARTY_INACTIVE',         'The customer''s account is not active any more: their details are entered as a walk-in''s.'),
    ('ESTIMATE_GOLD_TAKEN',             'The old gold is left out: bill {{no}} already took it.'),
    ('ESTIMATE_ALREADY_BILLED',         'Already billed from this estimate: {{no}}.'),
    ('ESTIMATE_ALREADY_HELD',           'Held bills from this estimate: {{n}}. Look in the held bills first.'),
    -- the estimate page
    ('ESTIMATE_TITLE',                  'Estimate'),
    ('ESTIMATE_TITLE_NO',               'Estimate {{no}}'),
    ('ESTIMATE_NOT_A_BILL',             'Estimate, not a bill'),
    ('ESTIMATE_TO_BILL',                'Turn into bill'),
    ('ESTIMATE_PAID_NOT_SAVED',         'An estimate takes no payment: the ₹{{amount}} typed as paid was not saved.'),
    ('ESTIMATE_PAN_NEEDED',             'The bill for this will need a PAN (above ₹{{limit}}). Tell the customer.'),
    ('ESTIMATE_DATE',                   'Date'),
    ('ESTIMATE_VALID_UNTIL',            'Valid until'),
    ('ESTIMATE_BY',                     'Made by'),
    ('ESTIMATE_ITEM',                   'Item'),
    ('ESTIMATE_BILLS',                  'Bill no.'),
    ('ESTIMATE_TOTAL_WITH_GST',         'Total with GST'),
    ('ESTIMATE_PRICE',                  'Estimated price'),
    ('ESTIMATE_PRICE_NOTE',             'The final price follows the rate on the day of the bill.'),
    ('ESTIMATE_PRINT_USE_BUTTON',       'Use the Print button on the estimate.'),
    ('ESTIMATE_STATUS_OPEN',            'Open'),
    ('ESTIMATE_STATUS_PART_SOLD',       'Part sold'),
    ('ESTIMATE_STATUS_SOLD',            'Sold'),
    ('ESTIMATE_STATUS_EXPIRED',         'Expired'),
    -- the list
    ('ESTIMATES_TITLE',                 'Estimates'),
    ('MENU_ESTIMATES_HINT',             'Find an estimate, see what was never billed'),
    ('ESTIMATE_NUMBER',                 'Estimate no.'),
    ('ESTIMATE_NUMBER_HINT',            'e.g. 123 or MAIN/E2627/000123'),
    ('ESTIMATES_NEVER_BILLED',          'Pieces never billed'),
    ('ESTIMATES_PIECES_BILLED',         'Pieces billed'),
    ('ESTIMATES_N_OF_M',                '{{n}} of {{m}}'),
    ('ESTIMATES_REMOVED',               'Removed from stock: {{tags}}'),
    ('ESTIMATES_SHOWN',                 'Shown: {{range}}'),
    ('ESTIMATES_ALL_DATES',             'all dates'),
    ('ESTIMATES_EMPTY',                 'No estimates match.'),
    -- the print
    ('PRINT_ESTIMATE',                  'Estimate'),
    ('PRINT_ESTIMATE_BAND',             'ESTIMATE - NOT A BILL'),
    ('PRINT_ESTIMATE_VALID_UNTIL',      'Valid until {{date}}'),
    ('PRINT_ESTIMATE_NO',               'Estimate no.'),
    ('PRINT_ESTIMATE_FOR',              'Estimate for'),
    ('PRINT_ESTIMATE_TOTAL',            'Total with GST'),
    ('PRINT_ESTIMATE_PRICE',            'Estimated price'),
    ('PRINT_ESTIMATE_OLD_GOLD',         'Customer''s old gold, not taken yet'),
    ('PRINT_ESTIMATE_NOTE',             'Estimated price. The final price follows the rate on the day of the bill.');

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
SELECT code, 'SALES', 'CLIENT', 'INFO', 'INLINE' FROM tmp_estimate_texts
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, message_text)
SELECT code, 'en', caption FROM tmp_estimate_texts
ON CONFLICT (message_code, lang_code) DO NOTHING;

DROP TABLE IF EXISTS tmp_estimate_texts;

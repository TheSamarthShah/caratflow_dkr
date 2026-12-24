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

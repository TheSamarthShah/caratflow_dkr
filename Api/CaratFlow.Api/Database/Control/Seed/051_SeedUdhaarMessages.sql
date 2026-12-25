-- ============================================================================
-- Udhaar (D24, client migration 124): messages the server sends. The screens' texts are in 052. English only for now.
-- Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING.
-- ============================================================================

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES ('ACCOUNT_APPEND_ONLY',           'LEDGER', 'SERVER', 'ERROR', 'DIALOG'),
       ('ACCOUNT_ROLE_NOT_ALLOWED',      'LEDGER', 'SERVER', 'ERROR', 'DIALOG'),
       ('ACCOUNT_CORRECTION_INVALID',    'LEDGER', 'SERVER', 'ERROR', 'DIALOG'),
       ('OPENING_EXISTS',                'LEDGER', 'SERVER', 'ERROR', 'DIALOG'),
       ('ACCOUNT_RECEIPT_MISMATCH',      'LEDGER', 'SERVER', 'ERROR', 'DIALOG'),
       ('ACCOUNT_MOVED',                 'LEDGER', 'SERVER', 'ERROR', 'DIALOG'),
       ('UDHAAR_NEEDS_PARTY',            'LEDGER', 'BOTH',   'ERROR', 'INLINE'),
       ('UDHAAR_OVER_LIMIT',             'LEDGER', 'SERVER', 'ERROR', 'DIALOG'),
       ('CASH_RECEIPT_LIMIT_REACHED',    'LEDGER', 'SERVER', 'ERROR', 'DIALOG'),
       ('CASH_THIS_BILL_LIMIT_REACHED',  'LEDGER', 'SERVER', 'ERROR', 'DIALOG'),
       ('CASH_BILL_LIMIT_REACHED',       'LEDGER', 'SERVER', 'ERROR', 'DIALOG'),
       ('PARTY_HAS_BALANCE',             'LEDGER', 'SERVER', 'ERROR', 'INLINE'),
       ('RECEIPT_MORE_THAN_OWED',        'LEDGER', 'SERVER', 'ERROR', 'DIALOG'),
       ('RECEIPT_DUE_CHANGED',           'LEDGER', 'SERVER', 'ERROR', 'DIALOG'),
       ('RECEIPT_PARTS_TOO_MUCH',        'LEDGER', 'BOTH',   'ERROR', 'INLINE'),
       ('RECEIPT_KEY_OTHER_BRANCH',      'LEDGER', 'SERVER', 'ERROR', 'DIALOG'),
       ('RECEIPT_SERIES_FULL',           'LEDGER', 'SERVER', 'ERROR', 'DIALOG'),
       ('RECEIPT_SHOP_DETAILS_MISSING',  'LEDGER', 'SERVER', 'ERROR', 'DIALOG'),
       ('RECEIPT_ALREADY_CORRECTED',     'LEDGER', 'SERVER', 'ERROR', 'DIALOG'),
       ('PAY_BACK_TOO_MUCH',             'LEDGER', 'SERVER', 'ERROR', 'INLINE'),
       -- What a row of the account is: in messages, on the screens and on prints.
       ('UDHAAR_KIND_OPENING',           'LEDGER', 'BOTH',   'INFO',  'INLINE'),
       ('UDHAAR_KIND_BILL',              'LEDGER', 'BOTH',   'INFO',  'INLINE'),
       ('UDHAAR_KIND_BILL_VOID',         'LEDGER', 'BOTH',   'INFO',  'INLINE'),
       ('UDHAAR_KIND_RECEIPT',           'LEDGER', 'BOTH',   'INFO',  'INLINE'),
       ('UDHAAR_KIND_PAID_BACK',         'LEDGER', 'BOTH',   'INFO',  'INLINE'),
       -- Lines of the evening summary (D23), on its page and in the message.
       ('SUMMARY_ON_UDHAAR',             'SUMMARY', 'BOTH',  'INFO',  'INLINE'),
       ('SUMMARY_UDHAAR_RECEIVED',       'SUMMARY', 'BOTH',  'INFO',  'INLINE'),
       ('SUMMARY_RECEIPT_CORRECTED',     'SUMMARY', 'BOTH',  'INFO',  'INLINE'),
       ('SUMMARY_PAID_BACK',             'SUMMARY', 'BOTH',  'INFO',  'INLINE'),
       ('SUMMARY_OPENINGS',              'SUMMARY', 'BOTH',  'INFO',  'INLINE'),
       ('SUMMARY_OPENING_CORRECTED',     'SUMMARY', 'BOTH',  'INFO',  'INLINE')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
VALUES ('ACCOUNT_APPEND_ONLY', 'en', 'Not allowed', 'Receipts and customer accounts are never changed or deleted. Correct a mistake with a correction.'),
       ('ACCOUNT_ROLE_NOT_ALLOWED', 'en', 'Not allowed', 'Your role may not write this on a customer''s account.'),
       ('ACCOUNT_CORRECTION_INVALID', 'en', 'Not allowed', 'Only something that is not itself a correction can be corrected, by its exact opposite.'),
       ('OPENING_EXISTS', 'en', 'Already entered', 'This customer already has an opening balance. Correct that one first, then enter the right amount.'),
       ('ACCOUNT_RECEIPT_MISMATCH', 'en', 'Not saved', 'The receipt does not fit this customer''s open bills. Open the customer again.'),
       ('ACCOUNT_MOVED', 'en', 'Not saved', 'This customer''s account changed at the same moment. Try again.'),
       ('UDHAAR_NEEDS_PARTY', 'en', NULL, 'Udhaar is only for a saved customer. Pick the customer, or take the full amount.'),
       ('UDHAAR_OVER_LIMIT', 'en', 'Over the limit', 'The customer owes ₹{{owes}}. With ₹{{rest}} from this bill it would be ₹{{after}}: ₹{{over}} above the limit of ₹{{limit}}.'),
       ('CASH_RECEIPT_LIMIT_REACHED', 'en', 'Too much cash', 'Cash from one customer in a day must stay below ₹{{limit}}. Already taken today: ₹{{earlier}}; with this receipt: ₹{{cash}} more. Take the rest by card, UPI, bank or cheque.'),
       ('CASH_THIS_BILL_LIMIT_REACHED', 'en', 'Too much cash', 'Cash for one bill must stay below ₹{{limit}} in total. With cash the customer paid earlier and uses now, this bill would have ₹{{total}} in cash. Take the money another way.'),
       ('CASH_BILL_LIMIT_REACHED', 'en', 'Too much cash', 'Cash for one bill must stay below ₹{{limit}} in total, on all days together. For {{bill}} it would be ₹{{total}}. Take the money another way.'),
       ('PARTY_HAS_BALANCE', 'en', NULL, 'This customer''s account is not even (₹{{balance}}). Settle it before deactivating.'),
       ('RECEIPT_MORE_THAN_OWED', 'en', 'More than is owed', 'The customer owes ₹{{owes}}. Keep ₹{{extra}} as their credit?'),
       ('RECEIPT_DUE_CHANGED', 'en', 'The account changed', '₹{{due}} is due on {{bill}} now. Check the amounts and save again.'),
       ('RECEIPT_PARTS_TOO_MUCH', 'en', NULL, 'The parts add up to ₹{{named}}, but the receipt is for ₹{{amount}}.'),
       ('RECEIPT_KEY_OTHER_BRANCH', 'en', 'Not saved', 'This receipt was started at another branch. Start a new one.'),
       ('RECEIPT_SERIES_FULL', 'en', 'Not saved', '{{branch}} has used all its receipt numbers of this year.'),
       ('RECEIPT_SHOP_DETAILS_MISSING', 'en', 'Not saved', '{{branch}} can''t give receipts yet. Missing: {{missing}}.'),
       ('RECEIPT_ALREADY_CORRECTED', 'en', 'Already corrected', 'This was already corrected. Nothing was changed now.'),
       ('PAY_BACK_TOO_MUCH', 'en', NULL, 'The customer''s credit is ₹{{credit}}.'),
       ('UDHAAR_KIND_OPENING', 'en', NULL, 'Opening balance'),
       ('UDHAAR_KIND_BILL', 'en', NULL, 'Bill'),
       ('UDHAAR_KIND_BILL_VOID', 'en', NULL, 'Bill cancelled'),
       ('UDHAAR_KIND_RECEIPT', 'en', NULL, 'Receipt'),
       ('UDHAAR_KIND_PAID_BACK', 'en', NULL, 'Credit paid back'),
       ('SUMMARY_ON_UDHAAR', 'en', NULL, 'New udhaar: {{amount}}, bills: {{bills}}'),
       ('SUMMARY_UDHAAR_RECEIVED', 'en', NULL, 'Udhaar received: {{list}}'),
       ('SUMMARY_RECEIPT_CORRECTED', 'en', NULL, 'Receipt {{first}} was taken back by {{by}}: {{list}} (correction {{no}})'),
       ('SUMMARY_PAID_BACK', 'en', NULL, 'Customer''s credit paid back by {{by}}: {{list}} ({{no}})'),
       ('SUMMARY_OPENINGS', 'en', NULL, 'Opening balances entered: {{count}}. Owed {{owed}}, advances {{advances}}'),
       ('SUMMARY_OPENING_CORRECTED', 'en', NULL, 'Opening balance of {{amount}} was taken back by {{by}}')
ON CONFLICT (message_code, lang_code) DO NOTHING;

-- ============================================================================
-- Payments to suppliers, opening balances, what is due (D27 step 2, client migration 134).
-- Hindi and Gujarati are in Translations/*.csv (seeds 900, 901).
-- Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING.
-- ============================================================================
CREATE TEMP TABLE tmp_supplier_texts (code VARCHAR(80) PRIMARY KEY, scope VARCHAR(10) NOT NULL, severity VARCHAR(10) NOT NULL,
                                      display_type VARCHAR(10) NOT NULL, caption TEXT NOT NULL) ON COMMIT DROP;
INSERT INTO tmp_supplier_texts (code, scope, severity, display_type, caption)
VALUES
    ('SUPPLIER_PAYMENT_INVALID', 'SERVER', 'ERROR', 'DIALOG', 'This could not be saved. Open the supplier''s account again and check it. Nothing was saved.'),
    ('SUPPLIER_OPENING_EXISTS', 'SERVER', 'ERROR', 'DIALOG', 'This supplier already has an opening balance. Take that one back first.'),
    ('SUPPLIER_INACTIVE', 'SERVER', 'ERROR', 'DIALOG', 'This supplier is not active. Make them an active supplier under Parties first. Nothing was saved.'),
    ('SUPPLIER_ALREADY_CORRECTED', 'SERVER', 'ERROR', 'DIALOG', 'This was already taken back. Nothing was saved.'),
    ('SUPPLIER_MORE_THAN_OWED', 'SERVER', 'WARNING', 'INLINE', 'The shop owes this supplier ₹{{owed}}. The other ₹{{extra}} would be an advance.'),
    ('SUPPLIER_DUE_CHANGED', 'SERVER', 'ERROR', 'DIALOG', 'Someone was faster: on {{bill}} ₹{{due}} is left now. Look at the list again. Nothing was saved.'),
    ('SUPPLIER_PARTS_TOO_MUCH', 'SERVER', 'ERROR', 'INLINE', 'The bills add up to ₹{{named}}, but only ₹{{amount}} is being paid.'),
    ('SUPPLIER_CASH_WARNING', 'SERVER', 'WARNING', 'INLINE', 'With this payment the supplier gets ₹{{total}} in cash today, all branches together. Above ₹{{limit}} a day the tax office may not accept the expense. Better pay by bank or cheque, or ask your CA.'),
    ('SUPPLIER_CHEQUE_DATE', 'SERVER', 'ERROR', 'INLINE', 'The date on the cheque must be between {{from}} and {{to}}.'),
    ('SUPPLIER_KEY_OTHER_BRANCH', 'SERVER', 'ERROR', 'DIALOG', 'This payment was already saved in another branch. Sign in there to see it.'),
    ('SUPPLIER_NOT_SETTLED', 'SERVER', 'ERROR', 'INLINE', 'The shop''s account with this supplier is not settled, so they must stay an active supplier.'),
    ('SUPPLIER_KIND_OPENING', 'BOTH', 'INFO', 'INLINE', 'Opening balance');

-- ---- day close (D21) -------------------------------------------------------------------------------------------------------
INSERT INTO tmp_supplier_texts (code, scope, severity, display_type, caption)
SELECT code, 'CLIENT', 'INFO', 'INLINE', caption FROM (VALUES
    ('CASH_SUPPLIERS_SINCE',         'Since the last closing, cash payments to suppliers: {{paid}}. Taken back: {{back}}. Money that was paid must be out of the drawer; money taken back must be in it again.'),
    ('CASH_SUPPLIERS_SO_FAR',        'Cash payments to suppliers so far: {{paid}}. Taken back: {{back}}. Money that was paid must be out of the drawer; money taken back must be in it again.'),
    ('CASH_TODAYS_SUPPLIERS_NOT_IN', 'Cash payments to suppliers today: {{paid}}. Taken back: {{back}}. They are not in this closing. They are counted when today is closed.'),
    ('CASH_MINUS_SUPPLIERS',         '− Paid to suppliers in cash'),
    ('CASH_PLUS_SUPPLIERS',          '+ Payments to suppliers taken back'),
    ('CASH_SINCE_COUNT_SUPPLIERS',   'Cash payments to suppliers since the count: {{suppliers}}.'),
    ('CASH_SUPPLIER_PAID',           'Paid to a supplier'),
    ('CASH_SUPPLIER_BACK',           'Payment to a supplier taken back'),
    ('CASH_SUPPLIERS_TITLE',         'Cash to suppliers'),
    ('CASH_VOUCHER',                 'Voucher'),
    ('CASH_SUPPLIERS_ELSEWHERE',     'Suppliers are paid under Purchases now. Don''t enter it here too.')
) AS t(code, caption);

-- ---- the evening summary (D23): the page in the reader's language, the message in English --------------------------------------
INSERT INTO tmp_supplier_texts (code, scope, severity, display_type, caption)
SELECT code, 'BOTH', 'INFO', 'INLINE', caption FROM (VALUES
    ('SUMMARY_SUPPLIER_CASH',              'Cash to a supplier: {{no}}, {{amount}}, by {{by}}{{more}}'),
    ('SUMMARY_SUPPLIER_CASH_TOTAL',        'Cash to suppliers: payments {{count}}, {{amount}}{{more}}'),
    ('SUMMARY_PART_CASH_ABOVE',            '{{total}} to them that day, above {{limit}}'),
    ('SUMMARY_PART_CASH_ABOVE_COUNT',      'above {{limit}} a day: {{count}}'),
    ('SUMMARY_SUPPLIER_CORRECTED',         'Payment to a supplier {{first}} taken back with {{no}}: {{list}}, by {{by}}'),
    ('SUMMARY_SUPPLIERS_PAID',             'Paid to suppliers: {{list}}'),
    ('SUMMARY_SUPPLIER_OPENINGS',          'Opening balances of suppliers entered: {{count}}. Owed to them {{owed}}, paid ahead {{advances}}'),
    ('SUMMARY_SUPPLIER_OPENING_CORRECTED', 'Opening balance of a supplier taken back: {{amount}}, by {{by}}'),
    ('SUMMARY_SUPPLIERS_SOON',             'To pay to suppliers within 7 days: bills {{count}}, {{amount}}'),
    ('SUMMARY_SUPPLIERS_OVERDUE',          'Overdue to suppliers: bills {{count}}, {{amount}}'),
    ('SUMMARY_CHEQUES_SOON',               'Cheques dated within 7 days: {{count}}, {{amount}}')
) AS t(code, caption);

-- ---- screens -------------------------------------------------------------------------------------------------------------
INSERT INTO tmp_supplier_texts (code, scope, severity, display_type, caption)
SELECT code, 'CLIENT', 'INFO', 'INLINE', caption FROM (VALUES
    ('SUPPLIER_PAY',                    'Pay'),
    ('SUPPLIER_PAY_TITLE',              'Pay a supplier'),
    ('SUPPLIER_PAY_SAVE',               'Save payment'),
    ('SUPPLIER_PAY_NEXT',               'Next payment'),
    ('SUPPLIER_DUE_FIRST',              'Due first'),
    ('SUPPLIER_TICK_HINT',              'Tick with Space what you pay. The amount is then filled in.'),
    ('SUPPLIER_STILL_DUE',              'Still to pay (₹)'),
    ('SUPPLIER_PAYS',                   'This payment (₹)'),
    ('SUPPLIER_CHEQUE_DAY',             'Date on the cheque'),
    ('SUPPLIER_NOTHING_OPEN',           'Nothing is owed to this supplier. What you pay now is an advance.'),
    ('SUPPLIER_ALREADY_PAID',           'Nothing is left to pay on this bill.'),
    ('SUPPLIER_ON_ACCOUNT',             'Without a bill: ₹{{amount}}. It pays what is due first.'),
    ('SUPPLIER_ADVANCE_ASK',            '₹{{amount}} is more than the shop owes. It will be an advance to the supplier.'),
    ('SUPPLIER_CASH_ASK',               'With this payment they get ₹{{total}} in cash today, all branches together. Above ₹{{limit}} a day the tax office may not accept the expense. Better pay by bank or cheque, or ask your CA.'),
    ('SUPPLIER_PAY_ASK',                'Pay ₹{{amount}} by {{mode}} to {{supplier}}?'),
    ('SUPPLIER_CHEQUE_DATED',           'cheque dated {{day}}'),
    ('SUPPLIER_AFTER',                  'After this: {{balance}}'),
    ('SUPPLIER_PARTS_MORE',             'The bills add up to ₹{{named}}, but only ₹{{amount}} is being paid.'),
    ('SUPPLIER_PAY_UNKNOWN_TITLE',      'No answer. The payment may be saved.'),
    ('SUPPLIER_PAY_UNKNOWN',            'Try again: it is never saved twice. Don''t enter another payment until you see the answer.'),
    ('SUPPLIER_PAY_LEAVE_UNKNOWN',      'The payment may already be saved. If you leave now, look at the supplier''s account before you enter it again.'),
    ('SUPPLIER_PAYMENT_SAVED_NO',       'Saved as payment {{no}}. Find it in the supplier''s account to print it.'),
    ('SUPPLIER_PAYMENT_TITLE',          'Payment to a supplier'),
    ('SUPPLIER_PAYMENT_NO',             'Payment no.'),
    ('SUPPLIER_PAYMENT_DIFFERENT',      'An earlier payment was already saved, and it is not what you sent now. This is the saved one. Compare it with the money you gave.'),
    ('SUPPLIER_TAKE_BACK',              'Take back payment'),
    ('SUPPLIER_TAKE_BACK_HINT',         'The whole payment is taken back with its own number, dated today, and the bills are open again. Then enter the right one. A cheque that bounced is taken back the same way.'),
    ('PAYMENT_PRINT_USE_BUTTON',        'To print this voucher, press Print on the page (Ctrl+P).'),
    ('SUPPLIER_EVEN',                   'Nothing is owed.'),
    ('SUPPLIER_PAID_AHEAD',             'The shop has paid ₹{{amount}} ahead'),
    ('SUPPLIER_INACTIVE_NOTE',          'This supplier is not active. Make them an active supplier under Parties before you pay them.'),
    ('SUPPLIER_NOT_ACTIVE',             'not active'),
    ('SUPPLIER_KIND_PAYMENT',           'Payment {{no}} · {{mode}}'),
    ('SUPPLIER_TAKES_BACK',             'takes back: {{no}}'),
    ('SUPPLIER_TAKEN_BACK',             'taken back'),
    ('SUPPLIER_TAKEN_BACK_BY',          'taken back by {{no}}'),
    ('SUPPLIER_STOOD_ON',               'as of {{day}}'),
    ('SUPPLIER_OPENING_SIDE',           'Before CaratFlow'),
    ('SUPPLIER_OPENING_OWE',            'the shop owed them'),
    ('SUPPLIER_OPENING_ADVANCE',        'the shop had paid them ahead'),
    ('SUPPLIER_OPENING_DAY',            'As of'),
    ('SUPPLIER_OPENING_DAY_HINT',       'The day this balance stood at.'),
    ('SUPPLIER_OPENING_WARNING',        'Only what was owed before CaratFlow. Leave out every bill that is also entered here as a purchase bill, or it is owed twice.'),
    ('SUPPLIER_OPENING_BACK_HINT',      'The opening balance is taken back with its opposite. Then enter the right one.'),
    ('SUPPLIER_PAYMENTS_TITLE',         'Payments to suppliers'),
    ('SUPPLIER_PAYMENTS_DAYS',          'Payments of these days'),
    ('SUPPLIER_PAYMENTS_CHEQUES',       'Cheques dated today or later'),
    ('SUPPLIER_PAYMENTS_HINT',          'Compare this list with the bank statement. Without days it shows the last 30.'),
    ('SUPPLIER_CHEQUES_HINT',           'Keep enough money in the bank on these days. Cheques taken back are not shown.'),
    ('SUPPLIER_PAYMENTS_NONE',          'No payment found.'),
    ('SUPPLIER_MODE_SUM',               '{{mode}}: {{count}} · ₹{{paid}}'),
    ('SUPPLIER_MODE_SUM_BACK',          '{{mode}}: {{count}} · ₹{{paid}}, taken back ₹{{back}}'),
    ('SUPPLIER_DUE_TITLE',              'What is due to suppliers'),
    ('SUPPLIER_DUE_BILL',               'Bills to pay'),
    ('SUPPLIER_DUE_SUPPLIER',           'Suppliers to pay'),
    ('SUPPLIER_DUE_ADVANCE',            'Suppliers paid ahead'),
    ('SUPPLIER_DUE_WHEN',               'When'),
    ('SUPPLIER_DUE_OVERDUE',            'Overdue'),
    ('SUPPLIER_DUE_SOON',               'Within 7 days'),
    ('SUPPLIER_DUE_LATER',              'Later'),
    ('SUPPLIER_DUE_NONE',               'No pay-by day'),
    ('SUPPLIER_DUE_SINCE',              'overdue, days: {{days}}'),
    ('SUPPLIER_DUE_TODAY',              'today'),
    ('SUPPLIER_DUE_IN',                 'days left: {{days}}'),
    ('SUPPLIER_ALL_BRANCHES',           'Bills of all branches'),
    ('SUPPLIER_DUE_SUM',                '{{when}}: {{count}} · ₹{{amount}}'),
    ('SUPPLIER_DUE_TOTAL',              'To pay: ₹{{amount}}'),
    ('SUPPLIER_ADVANCE_TOTAL',          'Paid ahead: ₹{{amount}}'),
    ('SUPPLIER_DUE_ENTER_PAYS',         'Press Enter to pay this row.'),
    ('SUPPLIER_DUE_ENTER_OPENS',        'Press Enter to open the supplier''s account.'),
    ('SUPPLIER_DUE_NOTHING',            'Nothing to pay here.'),
    ('SUPPLIER_ADVANCE_NONE',           'No supplier has been paid ahead.'),
    ('SUPPLIER_FIRST_DAY',              'First pay-by day'),
    ('SUPPLIER_ADVANCE_LEFT',           'Paid ahead (₹)'),
    ('SUPPLIER_LAST_PAID',              'Last paid'),
    ('MENU_SUPPLIER_DUE_HINT',          'Overdue, within 7 days and later'),
    ('MENU_SUPPLIER_PAY_HINT',          'Cash, UPI, bank or cheque, with a voucher'),
    ('MENU_SUPPLIER_PAYMENTS_HINT',     'To compare with the bank, and cheques to come'),
    ('ACCOUNT_WE_OWE_THEM',             'As a supplier, the shop owes them ₹{{amount}}. This is not set off.'),
    ('ACCOUNT_WE_PAID_AHEAD',           'As a supplier, the shop has paid them ₹{{amount}} ahead. This is not added.')
) AS t(code, caption);

-- ---- the voucher: always English (D9) ------------------------------------------------------------------------------------
INSERT INTO tmp_supplier_texts (code, scope, severity, display_type, caption)
SELECT code, 'CLIENT', 'INFO', 'INLINE', caption FROM (VALUES
    ('PRINT_VOUCHER',                   'Payment voucher'),
    ('PRINT_VOUCHER_BACK',              'Payment taken back'),
    ('PRINT_VOUCHER_BACK_FROM',         'Taken back from'),
    ('PRINT_VOUCHER_CORRECTS',          'Takes back payment {{no}}'),
    ('PRINT_CHEQUE_DATED',              'cheque dated {{day}}'),
    ('PRINT_VOUCHER_RECEIVED_CASH',     'Received Rs {{amount}} in CASH'),
    ('PRINT_VOUCHER_RECEIVED_UPI',      'Received Rs {{amount}} by UPI'),
    ('PRINT_VOUCHER_RECEIVED_BANK',     'Received Rs {{amount}} by BANK TRANSFER'),
    ('PRINT_VOUCHER_RECEIVED_CHEQUE',   'Received Rs {{amount}} by CHEQUE'),
    ('PRINT_SUPPLIER_SIGNATURE',        'Supplier''s signature')
) AS t(code, caption);

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
SELECT code, 'PURCHASE', scope, severity, display_type FROM tmp_supplier_texts
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, message_text)
SELECT code, 'en', caption FROM tmp_supplier_texts
ON CONFLICT (message_code, lang_code) DO NOTHING;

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

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
SELECT code, 'PURCHASE', scope, severity, display_type FROM tmp_supplier_texts
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, message_text)
SELECT code, 'en', caption FROM tmp_supplier_texts
ON CONFLICT (message_code, lang_code) DO NOTHING;

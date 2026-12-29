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

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
SELECT code, 'PURCHASE', scope, severity, display_type FROM tmp_supplier_texts
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, message_text)
SELECT code, 'en', caption FROM tmp_supplier_texts
ON CONFLICT (message_code, lang_code) DO NOTHING;

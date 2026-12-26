-- ============================================================================
-- Udhaar (D24, client migration 129): counted receipt prints, the cash in an opening advance, customers with credit.
-- Hindi and Gujarati are in Translations/*.csv (seeds 900, 901); PRINT_ texts are English only (D9).
-- Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING.
-- ============================================================================

-- 1. Errors.
INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES ('OPENING_CASH_TOO_MUCH', 'LEDGER', 'SERVER', 'ERROR', 'INLINE')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, message_text)
VALUES ('OPENING_CASH_TOO_MUCH', 'en', 'The cash can''t be more than the advance of ₹{{amount}}.')
ON CONFLICT (message_code, lang_code) DO NOTHING;

-- 2. Captions.
CREATE TEMP TABLE tmp_receipt_print_texts (code VARCHAR(80) PRIMARY KEY, caption TEXT NOT NULL) ON COMMIT DROP;
INSERT INTO tmp_receipt_print_texts (code, caption)
VALUES
    ('OPENING_CASH', 'Of that, in cash'),
    ('OPENING_CASH_HINT', 'Type 0 if none of it was cash. It counts for the cash limit of the bill that uses the advance.'),
    ('ACCOUNT_CASH_PART', '₹{{amount}} of it in cash'),
    ('OWING_SHOW', 'Show'),
    ('OWING_SHOW_OWES', 'Customers who owe'),
    ('OWING_SHOW_CREDIT', 'Customers with credit'),
    ('OWING_AT_LEAST_DAYS', 'For at least (days)'),
    ('OWING_CREDIT', 'Credit'),
    ('OWING_CREDIT_SUM', 'Credit on {{day}}: ₹{{total}}. Customers: {{customers}}'),
    ('OWING_CREDIT_EMPTY', 'No customer has credit.'),
    ('MENU_OWING_CREDIT_HINT', 'Customers who owe money or have credit, oldest first'),
    ('RECEIPT_TIMES_PRINTED', 'Times printed: {{n}}'),
    ('RECEIPT_PRINT_USE_BUTTON', 'To print this receipt, press Print on the page (Ctrl+P).'),
    ('PRINT_RECEIPT_ORIGINAL', 'Original'),
    ('PRINT_PRINTED_AT', 'Printed {{at}} by {{by}}');

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
SELECT code, 'LEDGER', 'CLIENT', 'INFO', 'INLINE' FROM tmp_receipt_print_texts
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, message_text)
SELECT code, 'en', caption FROM tmp_receipt_print_texts
ON CONFLICT (message_code, lang_code) DO NOTHING;

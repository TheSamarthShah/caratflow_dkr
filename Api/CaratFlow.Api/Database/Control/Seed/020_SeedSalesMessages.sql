-- ============================================================================
-- Sales invoices (client migration 112, D18): server messages of the POST check, the billing claim,
-- the bill maths and the legal limits (Sales/Billing).
-- Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING.
-- ============================================================================

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES
    ('INVOICE_TOTALS_MISMATCH',  'SALES',     'SERVER', 'ERROR', 'DIALOG'),
    ('INVOICE_INCOMPLETE',       'SALES',     'SERVER', 'ERROR', 'DIALOG'),
    ('INVOICE_TAG_NOT_CLAIMED',  'SALES',     'SERVER', 'ERROR', 'DIALOG'),
    ('TAG_CHANGED_SINCE_SCAN',   'INVENTORY', 'SERVER', 'ERROR', 'DIALOG'),
    ('DISCOUNT_EXCEEDS_MAKING',  'SALES',     'SERVER', 'ERROR', 'INLINE'),
    ('CASH_LIMIT_REACHED',       'SALES',     'SERVER', 'ERROR', 'DIALOG'),
    ('PAN_REQUIRED',             'SALES',     'SERVER', 'ERROR', 'INLINE'),
    ('BUYER_DETAILS_REQUIRED',   'SALES',     'SERVER', 'ERROR', 'INLINE')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
VALUES
    ('INVOICE_TOTALS_MISMATCH',  'en', 'Bill not saved', 'The bill totals don''t match its lines and payments. Nothing was saved: reload the bill and try again.'),
    ('INVOICE_INCOMPLETE',       'en', 'Bill not saved', 'The bill needs at least one item, and an unpaid balance needs a customer account. Nothing was saved.'),
    ('INVOICE_TAG_NOT_CLAIMED',  'en', 'Bill not saved', 'A tag on this bill was not reserved for it, or changed since it was scanned. Scan the items again.'),
    ('TAG_CHANGED_SINCE_SCAN',   'en', 'Tag changed', 'Tag {{tagNo}} was changed after it was scanned. Scan it again to get the current weight and price.'),
    ('DISCOUNT_EXCEEDS_MAKING',  'en', NULL, 'The discount can''t be more than the making charge (₹{{max}}).'),
    ('CASH_LIMIT_REACHED',       'en', 'Too much cash', 'Cash from one customer in a day must stay below ₹{{limit}}. Already taken today: ₹{{earlier}}; on this bill: ₹{{cash}}. Take the rest by card, UPI, bank or cheque.'),
    ('PAN_REQUIRED',             'en', NULL, 'PAN is required on bills above ₹{{limit}}.'),
    ('BUYER_DETAILS_REQUIRED',   'en', NULL, 'Required on bills of ₹{{limit}} or more before GST.')
ON CONFLICT (message_code, lang_code) DO NOTHING;

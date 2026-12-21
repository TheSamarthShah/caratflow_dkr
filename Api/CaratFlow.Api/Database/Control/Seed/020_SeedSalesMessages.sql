-- ============================================================================
-- Sales invoices (client migration 112, D18): server messages of the POST check, the billing claim,
-- the bill maths, the legal limits (Sales/Billing) and pricing a bill (Sales/Invoices).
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
    ('BUYER_DETAILS_REQUIRED',   'SALES',     'SERVER', 'ERROR', 'INLINE'),
    ('RATE_NOT_SET',             'SALES',     'SERVER', 'ERROR', 'DIALOG'),
    ('BRANCH_STATE_INVALID',     'SALES',     'SERVER', 'ERROR', 'DIALOG'),
    ('TAX_RULE_NOT_AVAILABLE',   'SALES',     'SERVER', 'ERROR', 'DIALOG'),
    ('FINE_PURITY_NOT_SET',      'SALES',     'SERVER', 'ERROR', 'DIALOG'),
    ('OLD_METAL_NOT_ACCEPTED',   'SALES',     'SERVER', 'ERROR', 'INLINE')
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
    ('BUYER_DETAILS_REQUIRED',   'en', NULL, 'Required on bills of ₹{{limit}} or more before GST.'),
    ('RATE_NOT_SET',             'en', 'No rate', 'No rate is set for {{purity}}. Enter today''s rate, then try again.'),
    ('BRANCH_STATE_INVALID',     'en', 'Branch state missing', 'Branch {{branch}} has no valid GST state code (2 digits), so GST can''t be worked out. Set the branch''s state first.'),
    ('TAX_RULE_NOT_AVAILABLE',   'en', 'GST rule missing', 'The GST rule {{code}} is missing, inactive or has no valid HSN code. Bills can''t be priced until it is fixed.'),
    ('FINE_PURITY_NOT_SET',      'en', 'Fine purity not set', 'Old {{metal}} can''t be valued: exactly one active purity of this metal must be marked as the fine reference.'),
    ('OLD_METAL_NOT_ACCEPTED',   'en', NULL, 'Only old gold and silver can be taken in exchange.')
ON CONFLICT (message_code, lang_code) DO NOTHING;

-- ============================================================================
-- Voiding a posted bill (D18 "Void", client migration 116): server messages, the counter's void panel, the posted
-- bills list's strip and columns, the stock movement type and the change history tables. English only for now.
-- Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING.
-- ============================================================================

-- 1. Server messages
INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES ('VOID_ROLE_NOT_ALLOWED',           'SALES', 'SERVER', 'ERROR', 'DIALOG'),
       ('INVOICE_VOID_NOT_POSTED',         'SALES', 'SERVER', 'ERROR', 'TOAST'),
       ('VOID_REFUND_MISMATCH',            'SALES', 'SERVER', 'ERROR', 'INLINE'),
       ('VOID_OLD_GOLD_NOT_CONFIRMED',     'SALES', 'SERVER', 'ERROR', 'INLINE'),
       ('VOID_HUID_IN_STOCK',              'SALES', 'SERVER', 'ERROR', 'DIALOG'),
       ('VOID_HUID_IN_STOCK_OTHER_BRANCH', 'SALES', 'SERVER', 'ERROR', 'DIALOG'),
       ('INVOICE_ALREADY_VOIDED',          'SALES', 'SERVER', 'ERROR', 'INLINE'),
       ('INVOICE_REFUND_APPEND_ONLY',      'SALES', 'SERVER', 'ERROR', 'DIALOG'),
       ('INVOICE_REFUND_NOT_IN_VOID',      'SALES', 'SERVER', 'ERROR', 'DIALOG'),
       ('INVOICE_VOID_INCOMPLETE',         'SALES', 'SERVER', 'ERROR', 'DIALOG')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
VALUES ('VOID_ROLE_NOT_ALLOWED', 'en', 'Not allowed', 'Your role may not void this document.'),
       ('INVOICE_VOID_NOT_POSTED', 'en', NULL, 'Only a posted bill can be voided.'),
       ('VOID_REFUND_MISMATCH', 'en', NULL,
        'The money given back must equal what was paid: ₹{{paid}} paid, ₹{{refunded}} entered.'),
       ('VOID_OLD_GOLD_NOT_CONFIRMED', 'en', NULL,
        'Confirm that the customer got their old gold back (worth ₹{{amount}} on this bill).'),
       ('VOID_HUID_IN_STOCK', 'en', 'Can''t void this bill',
        'HUID {{huid}} is on tag {{tagNo}}, which is in stock now. One HUID can be in stock only once: sort out tag {{tagNo}} first. Nothing was changed.'),
       ('VOID_HUID_IN_STOCK_OTHER_BRANCH', 'en', 'Can''t void this bill',
        'HUID {{huid}} is on a tag in stock at another branch. One HUID can be in stock only once: ask that branch. Nothing was changed.'),
       ('INVOICE_ALREADY_VOIDED', 'en', 'Already cancelled',
        'Already cancelled by {{by}} at {{at}}. Refund recorded: {{refunds}}. Do not give money back again.'),
       ('INVOICE_REFUND_APPEND_ONLY', 'en', 'Not allowed', 'Refunds are a permanent record: they are never changed or deleted.'),
       ('INVOICE_REFUND_NOT_IN_VOID', 'en', 'Not allowed', 'A refund is recorded only while its bill is being voided.'),
       ('INVOICE_VOID_INCOMPLETE', 'en', 'Void not finished',
        'The void was not saved: the refunds, the old gold or the pieces back in stock did not match the bill. Nothing was changed.')
ON CONFLICT (message_code, lang_code) DO NOTHING;

-- 2. The counter's toasts
INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES ('BILL_PRINT_WAIT_VOID', 'SALES', 'CLIENT', 'INFO', 'TOAST')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
VALUES ('BILL_PRINT_WAIT_VOID', 'en', NULL, 'The void has no answer yet. Press Try again first, then print.')
ON CONFLICT (message_code, lang_code) DO NOTHING;

-- 3. Captions and texts of the screens
CREATE TEMP TABLE tmp_invoice_void_texts (code VARCHAR(100) PRIMARY KEY, caption TEXT NOT NULL) ON COMMIT DROP;

INSERT INTO tmp_invoice_void_texts (code, caption) VALUES
    -- the bill screen
    ('BILL_VOID',                   'Void'),
    ('BILL_VOIDING',                'Voiding…'),
    ('BILL_VOIDED_BY',              'Voided by'),
    ('BILL_VOID_UNKNOWN_TITLE',     'This bill may already be voided'),
    ('BILL_VOID_UNKNOWN',           'No answer from the server. Do not give money back yet. Try again: a bill is never voided or refunded twice.'),
    ('BILL_LEAVE_VOID',             'This bill may already be voided. Open it again and check before you give money back.'),
    -- the void panel
    ('VOID_TITLE',                  'Void bill {{no}}?'),
    ('VOID_PAID',                   'The customer paid ₹{{paid}}. The pieces go back to stock; the bill number stays used.'),
    ('VOID_REASON',                 'Reason'),
    ('VOID_REASON_HINT',            'Why is the bill voided? Kept with the bill.'),
    ('VOID_OLD_GOLD_RETURNED',      'Old gold given back'),
    ('VOID_OLD_GOLD_HINT',          'This bill took old gold worth ₹{{amount}}. Give it back to the customer and tick the box.'),
    ('VOID_REFUNDS',                'Money given back'),
    ('VOID_NO_REFUND',              'Nothing was paid, so no money goes back.'),
    ('VOID_CONFIRM',                'Void now'),
    ('VOID_WARN_EARLIER_MONTH',     'This bill is from an earlier month: its GST may already be filed. Ask your CA.'),
    ('VOID_WARN_MORE_CASH',         'More cash back (₹{{refunded}}) than was paid in cash (₹{{paid}}).'),
    ('VOID_REFUND_ROW_ERROR',       'Refund {{row}}, {{field}}: {{message}}'),
    -- the posted bills list
    ('BILLS_VOIDED',                'Voided'),
    ('BILLS_REFUNDED',              'Given back'),
    ('BILLS_DRAWER',                'In the drawer'),
    ('BILLS_VOIDED_AT',             'Voided at'),
    ('BILLS_VOIDED_BY',             'Voided by'),
    ('BILLS_VOID_REASON',           'Void reason'),
    ('BILLS_VOID_NOTE',             'Check'),
    ('BILLS_VOID_AFTER_COPIES',     'Voided after {{n}} copies printed'),
    ('BILLS_VOID_BY_POSTER',        'Voided by the person who posted it'),
    -- stock movements and the change history
    ('MOVEMENT_SALE_VOID',          'Sale voided'),
    ('AUDIT_TABLE_INVOICES',        'Bills'),
    ('AUDIT_TABLE_INVOICE_REFUNDS', 'Bill refunds');

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
SELECT code, 'SALES', 'CLIENT', 'INFO', 'INLINE'
FROM tmp_invoice_void_texts
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
SELECT code, 'en', NULL, caption FROM tmp_invoice_void_texts
ON CONFLICT (message_code, lang_code) DO NOTHING;

DROP TABLE IF EXISTS tmp_invoice_void_texts;

-- 4. The list's note: the strip now counts voided bills too. 023 inserts the old text with DO NOTHING, so the new
--    text needs an UPDATE. It changes only the old seed text: a text the owner edited is left alone.
UPDATE core.app_message_translations
SET message_text = 'Over every page. Bills and net: posted bills of these days. Received: payments of these days'' bills, also ones voided later. Given back: refunds made on these days.'
WHERE message_code = 'BILLS_SUMS_NOTE' AND lang_code = 'en'
  AND message_text = 'Posted bills only, over every page; void bills are not counted';

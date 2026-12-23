-- ============================================================================
-- Printing a posted bill as a tax invoice (D18 "Printing", client migration 115): server messages, the counter's
-- messages about Ctrl+P, and the captions of the printed page. English only for now.
-- Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING.
-- ============================================================================

-- 1. Server messages
INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES ('INVOICE_NOT_POSTED',        'SALES', 'SERVER', 'ERROR', 'TOAST'),
       ('INVOICE_NO_SELLER_DETAILS', 'SALES', 'SERVER', 'ERROR', 'DIALOG'),
       ('INVOICE_PRINT_APPEND_ONLY', 'SALES', 'SERVER', 'ERROR', 'DIALOG')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
VALUES ('INVOICE_NOT_POSTED', 'en', NULL, 'Post the bill first. Only a posted bill can be printed.'),
       ('INVOICE_NO_SELLER_DETAILS', 'en', 'Can''t print this bill',
        'Bill {{no}} was posted before the shop''s details were stored on each bill, so it can''t be printed as a tax invoice. Ask the owner how to give the customer a copy.'),
       ('INVOICE_PRINT_APPEND_ONLY', 'en', 'Not allowed', 'The record of printed copies is permanent: it is never changed or deleted.')
ON CONFLICT (message_code, lang_code) DO NOTHING;

-- 2. The counter's messages about printing (toasts it shows itself)
INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES ('BILL_PRINT_POST_FIRST',  'SALES', 'CLIENT', 'INFO',    'TOAST'),
       ('BILL_PRINT_WAIT_POST',   'SALES', 'CLIENT', 'INFO',    'TOAST'),
       ('BILL_PRINT_NOT_ALLOWED', 'SALES', 'CLIENT', 'WARNING', 'TOAST'),
       ('BILL_PRINT_NO_ANSWER',   'SALES', 'CLIENT', 'ERROR',   'TOAST'),
       ('BILL_PRINT_REFUSED',     'SALES', 'CLIENT', 'ERROR',   'TOAST'),
       ('BILL_PRINT_LOAD_FAILED', 'SALES', 'CLIENT', 'ERROR',   'TOAST'),
       ('BILL_PRINT_FAILED',      'SALES', 'CLIENT', 'ERROR',   'TOAST')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
VALUES ('BILL_PRINT_POST_FIRST',  'en', NULL, 'Post the bill first. Only a posted bill can be printed.'),
       ('BILL_PRINT_WAIT_POST',   'en', NULL, 'The bill is still being posted. Wait until it shows its number, then print.'),
       ('BILL_PRINT_NOT_ALLOWED', 'en', NULL, 'You may look at bills, but not print them. Ask a cashier or the manager.'),
       ('BILL_PRINT_NO_ANSWER',   'en', NULL, 'The server did not answer, so nothing was printed. Press Print again.'),
       ('BILL_PRINT_REFUSED',     'en', NULL, 'This bill could not be printed.'),
       ('BILL_PRINT_LOAD_FAILED', 'en', NULL,
        'The print page could not be loaded, so nothing was printed and no copy was counted. Check the connection and press Print again; if it keeps failing, reload the page.'),
       ('BILL_PRINT_FAILED',      'en', NULL, 'Copy {{n}} was counted but did not print. Press Print again.')
ON CONFLICT (message_code, lang_code) DO NOTHING;

-- 3. Captions: the counter's print slot and the printed page
CREATE TEMP TABLE tmp_print_texts (code VARCHAR(100) PRIMARY KEY, caption TEXT NOT NULL) ON COMMIT DROP;

INSERT INTO tmp_print_texts (code, caption) VALUES
    -- counter
    ('BILL_PRINT',                 'Print'),
    ('BILL_PRINTING',              'Printing…'),
    ('BILL_PAPER',                 'Paper'),
    ('BILL_PAPER_A4',              'A4'),
    ('BILL_PAPER_A5',              'A5'),
    ('BILL_PRINT_USE_BUTTON',      'Use the Print button on a posted bill.'),
    -- safety marks
    ('PRINT_SAMPLE_BAND',          'SAMPLE - NOT A TAX INVOICE'),
    ('PRINT_SAMPLE_REASON',        'The GST rules of this software are not yet confirmed by a chartered accountant.'),
    ('PRINT_VOID_WATERMARK',       'VOID'),
    ('PRINT_VOID_BAND',            'VOID - THIS BILL WAS CANCELLED'),
    ('PRINT_VOID_REASON',          'It is not a valid tax invoice. Keep it only as a record.'),
    ('PRINT_ORIGINAL',             'Original for recipient'),
    ('PRINT_REPRINT',              'Reprint, copy {{n}}'),
    -- header and parties
    ('PRINT_TAX_INVOICE',          'Tax invoice'),
    ('PRINT_INVOICE_NO',           'Invoice no.'),
    ('PRINT_DATE',                 'Date'),
    ('PRINT_REVERSE_CHARGE',       'Reverse charge'),
    ('PRINT_NO',                   'No'),
    ('PRINT_PHONE',                'Ph'),
    ('PRINT_STATE',                'State'),
    ('PRINT_GSTIN',                'GSTIN'),
    ('PRINT_BIS_LICENCE',          'BIS licence'),
    ('PRINT_BILL_TO',              'Bill to'),
    ('PRINT_UNREGISTERED',         'Unregistered'),
    ('PRINT_PLACE_OF_SUPPLY',      'Place of supply'),
    -- lines
    ('PRINT_COL_ITEM',             'Item, purity, HUID'),
    ('PRINT_COL_HSN',              'HSN'),
    ('PRINT_COL_QTY',              'Qty'),
    ('PRINT_COL_GROSS',            'Gross g'),
    ('PRINT_COL_STONE_WT',         'Stone g'),
    ('PRINT_COL_NET',              'Net g'),
    ('PRINT_COL_RATE',             'Rate/g'),
    ('PRINT_COL_METAL',            'Metal value'),
    ('PRINT_COL_MAKING',           'Making'),
    ('PRINT_COL_STONES',           'Stones'),
    ('PRINT_COL_DISCOUNT',         'Discount'),
    ('PRINT_COL_TAXABLE',          'Taxable value'),
    ('PRINT_HUID',                 'HUID'),
    ('PRINT_TAG',                  'Tag'),
    ('PRINT_ONE_PIECE',            '1 pc'),
    ('PRINT_PIECES',               'Pieces {{n}}'),
    -- GST summary and old gold
    ('PRINT_GST_SUMMARY',          'GST by HSN and rate'),
    ('PRINT_CGST',                 'CGST'),
    ('PRINT_SGST',                 'SGST'),
    ('PRINT_IGST',                 'IGST'),
    ('PRINT_CGST_PERCENT',         'CGST %'),
    ('PRINT_SGST_PERCENT',         'SGST %'),
    ('PRINT_IGST_PERCENT',         'IGST %'),
    ('PRINT_OLD_GOLD',             'Old gold received'),
    ('PRINT_COL_DESCRIPTION',      'Description'),
    ('PRINT_COL_LESS',             'Less g'),
    ('PRINT_COL_TOUCH',            'Touch %'),
    ('PRINT_COL_FINE',             'Fine g'),
    ('PRINT_COL_AMOUNT',           'Amount'),
    -- totals and signatures
    ('PRINT_TAXABLE_VALUE',        'Taxable value'),
    ('PRINT_INVOICE_TOTAL',        'Invoice total'),
    ('PRINT_LESS_OLD_GOLD',        'Less old gold'),
    ('PRINT_ROUND_OFF',            'Round-off'),
    ('PRINT_NET_PAYABLE',          'Net payable'),
    ('PRINT_PAID',                 'Paid'),
    ('PRINT_CUSTOMER_SIGNATURE',   'Customer''s signature'),
    ('PRINT_FOR',                  'For {{name}}'),
    ('PRINT_AUTHORISED_SIGNATORY', 'Authorised signatory'),
    ('PRINT_PAGE',                 'Page');

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
SELECT code, 'SALES', 'CLIENT', 'INFO', 'INLINE' FROM tmp_print_texts
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
SELECT code, 'en', NULL, caption FROM tmp_print_texts
ON CONFLICT (message_code, lang_code) DO NOTHING;

DROP TABLE IF EXISTS tmp_print_texts;

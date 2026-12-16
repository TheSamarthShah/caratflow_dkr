-- ============================================================================
-- UI texts for the dev sale document (/dev/form-playground, DocumentTemplate layout):
-- its own header/line fields, shell modules, totals rail and status texts.
-- Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING. Placeholders use {{name}}.
-- ============================================================================

CREATE TEMP TABLE tmp_sale_document_texts (code VARCHAR(100) PRIMARY KEY, caption TEXT NOT NULL) ON COMMIT DROP;

INSERT INTO tmp_sale_document_texts (code, caption) VALUES
    ('APP_NAME',            'CaratFlow'),
    ('NAV_SALES',           'Sales'),
    ('NAV_PURCHASE',        'Purchase'),
    ('NAV_STOCK',           'Stock'),
    ('NAV_KARIGAR',         'Karigar'),
    ('NAV_LEDGER',          'Ledger'),
    ('NAV_REPORTS',         'Reports'),
    ('UNIT_INR',            '₹'),
    ('UNIT_PER_G',          '/g'),
    ('UNIT_G',              'g'),
    ('SALE_DEMO_BRANCH',    'Main Showroom'),
    ('SALE_FY',             'FY'),
    ('SALE_BILL_NO',        'Bill #{{id}}'),
    ('SALE_HEADER',         'Bill'),
    ('SALE_TOTALS',         'Totals'),
    ('SALE_LINE_COUNT',     'Lines'),
    ('SALE_LINE_NO',        'Line {{n}}'),
    ('SALE_STATUS_UNSAVED', 'Unsaved changes'),
    ('SALE_STATUS_LOGGED',  'Saved to the console'),
    ('SALE_BILL_ID',        'Bill id'),
    ('SALE_CUSTOMER',       'Customer'),
    ('SALE_PHONE',          'Mobile'),
    ('SALE_BILL_DATE',      'Bill date'),
    ('SALE_NET_WT',         'Net wt'),
    ('SALE_FINE_WT',        'Fine wt'),
    ('SALE_ROW_VERSION',    'Row version'),
    ('SALE_LINE_ID',        'Line id'),
    ('SALE_TAG_NO',         'Tag'),
    ('SALE_GROSS_WT',       'Gross wt'),
    ('SALE_STONE_WT',       'Stone wt'),
    ('SALE_PURITY',         'Purity'),
    ('SALE_PURITY_999',     '24K (99.9)'),
    ('SALE_PURITY_916',     '22K (91.6)'),
    ('SALE_PURITY_750',     '18K (75.0)');

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
SELECT code, 'COMMON', 'CLIENT', 'INFO', 'INLINE'
FROM tmp_sale_document_texts
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
SELECT code, 'en', NULL, caption FROM tmp_sale_document_texts
ON CONFLICT (message_code, lang_code) DO NOTHING;

DROP TABLE IF EXISTS tmp_sale_document_texts;

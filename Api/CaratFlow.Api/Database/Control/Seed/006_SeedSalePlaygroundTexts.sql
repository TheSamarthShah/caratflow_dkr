CREATE TEMP TABLE tmp_sale_texts (code VARCHAR(80) PRIMARY KEY, caption TEXT NOT NULL) ON COMMIT DROP;

INSERT INTO tmp_sale_texts (code, caption) VALUES
    ('CF_GRID_DELETED', 'Row deleted. Ctrl+Z to undo.'),
    ('SALE_RATE', 'Rate per gram'),
    ('SALE_LINES', 'Sale lines'),
    ('SALE_MAKING', 'Making charge'),
    ('SALE_AMOUNT', 'Amount'),
    ('SALE_DEMO', 'Sale document'),
    ('SALE_SCAN_HINT', 'Scan T0004 to T0050 on the blank line. F2 searches, F6 switches sections and Ctrl+S logs the sale.'),
    ('SALE_GROSS_ERROR', 'Check the gross weight against the tag.'),
    ('SALE_MAKING_ERROR', 'Check the making charge against the agreed rate.');

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
SELECT code, 'COMMON', 'CLIENT', CASE WHEN code LIKE '%ERROR' THEN 'ERROR' ELSE 'INFO' END, 'INLINE'
FROM tmp_sale_texts
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
SELECT code, 'en', NULL, caption FROM tmp_sale_texts
ON CONFLICT (message_code, lang_code) DO NOTHING;

DROP TABLE IF EXISTS tmp_sale_texts;

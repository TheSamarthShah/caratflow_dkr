-- ============================================================================
-- Change history report (D15): names of the bill tables whose rows the report lists but had no name for, so the
-- report showed `sales.invoice_line` and the like. Client texts. English only for now.
-- Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING.
-- ============================================================================

CREATE TEMP TABLE tmp_history_table_texts (code VARCHAR(100) PRIMARY KEY, caption TEXT NOT NULL) ON COMMIT DROP;
INSERT INTO tmp_history_table_texts (code, caption) VALUES
    ('AUDIT_TABLE_INVOICE_LINES',    'Bill lines'),
    ('AUDIT_TABLE_INVOICE_OLD_GOLD', 'Bill old gold'),
    ('AUDIT_TABLE_INVOICE_PAYMENTS', 'Bill payments');

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
SELECT code, 'CORE', 'CLIENT', 'INFO', 'INLINE' FROM tmp_history_table_texts
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, message_text)
SELECT code, 'en', caption FROM tmp_history_table_texts
ON CONFLICT (message_code, lang_code) DO NOTHING;

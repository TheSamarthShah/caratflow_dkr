-- ============================================================================
-- UI texts for the @cf/ui editors restyled to docs/design-system (no mat-form-field):
-- machine-source chips, calculated mark, calendar button, "changed from" hint,
-- lookup list key footer, app shell and error summary.
-- Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING. Placeholders use {{name}}.
-- ============================================================================

CREATE TEMP TABLE tmp_cf_ui_design_texts (
    code         VARCHAR(100) PRIMARY KEY,
    module       VARCHAR(30)  NOT NULL,
    severity     VARCHAR(15)  NOT NULL,
    display_type VARCHAR(15)  NOT NULL,
    message_text TEXT         NOT NULL
) ON COMMIT DROP;

INSERT INTO tmp_cf_ui_design_texts (code, module, severity, display_type, message_text)
VALUES
    ('CF_SOURCE_AI',          'COMMON', 'INFO', 'INLINE', 'AI'),
    ('CF_SOURCE_SCALE',       'COMMON', 'INFO', 'INLINE', 'Scale'),
    ('CF_SOURCE_BARCODE',     'COMMON', 'INFO', 'INLINE', 'Barcode'),
    ('CF_CALCULATED',         'COMMON', 'INFO', 'INLINE', 'Calculated'),
    ('CF_OPEN_CALENDAR',      'COMMON', 'INFO', 'INLINE', 'Open calendar (Alt+↓)'),
    ('CF_CHANGED_FROM',       'COMMON', 'INFO', 'INLINE', 'Changed from {{value}}'),
    ('CF_LOOKUP_KEYS_PICK',   'COMMON', 'INFO', 'INLINE', '↑↓ choose · Enter pick'),
    ('CF_LOOKUP_KEYS_SEARCH', 'COMMON', 'INFO', 'INLINE', 'F2 full search'),
    ('CF_SHELL_MODULES',      'COMMON', 'INFO', 'INLINE', 'Modules'),
    ('CF_ERRORS_TITLE',       'COMMON', 'INFO', 'INLINE', 'Fix these before saving ({{count}})');

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
SELECT code, module, 'CLIENT', severity, display_type
FROM tmp_cf_ui_design_texts
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
SELECT code, 'en', NULL, message_text
FROM tmp_cf_ui_design_texts
ON CONFLICT (message_code, lang_code) DO NOTHING;

DROP TABLE IF EXISTS tmp_cf_ui_design_texts;

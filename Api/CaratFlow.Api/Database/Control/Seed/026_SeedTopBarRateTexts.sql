-- ============================================================================
-- M3: today's rates in the top bar (22K, 18K, silver). English only for now.
-- Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING.
-- ============================================================================

CREATE TEMP TABLE tmp_top_bar_rate_texts (code VARCHAR(100) PRIMARY KEY, caption TEXT NOT NULL) ON COMMIT DROP;

INSERT INTO tmp_top_bar_rate_texts (code, caption) VALUES
    ('RATE_CHIPS',          'Today''s rates'),
    ('RATE_CHIP_AU916',     '22K'),
    ('RATE_CHIP_AU750',     '18K'),
    ('RATE_CHIP_AG999',     'Silver'),
    ('RATE_CHIP_PER_10G',   '/10 g'),
    ('RATE_CHIP_PER_KG',    '/kg'),
    ('RATE_SET_TODAY',      'Set today''s rate'),
    ('RATE_CHIPS_AS_OF',    'Not updated since {{time}}');

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
SELECT code, 'MASTERS', 'CLIENT', 'INFO', 'INLINE'
FROM tmp_top_bar_rate_texts
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
SELECT code, 'en', NULL, caption FROM tmp_top_bar_rate_texts
ON CONFLICT (message_code, lang_code) DO NOTHING;

DROP TABLE IF EXISTS tmp_top_bar_rate_texts;

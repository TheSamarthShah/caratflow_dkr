-- ============================================================================
-- Close the day (D21): the coins box takes the rupee total of all coins, not how many. Its old caption "Coins" sat
-- under the "how many notes" rows and read like a count, so the field gets a clearer caption and a hint. New codes
-- because seeds never change an existing text. Client texts. English only for now.
-- Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING.
-- ============================================================================

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES ('CASH_COINS_TOTAL', 'CASH', 'CLIENT', 'INFO', 'INLINE'),
       ('CASH_COINS_HINT',  'CASH', 'CLIENT', 'INFO', 'INLINE')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, message_text)
VALUES ('CASH_COINS_TOTAL', 'en', 'Coins (total ₹)'),
       ('CASH_COINS_HINT',  'en', 'The value of all coins together, e.g. 87 for ₹87. Not how many coins.')
ON CONFLICT (message_code, lang_code) DO NOTHING;

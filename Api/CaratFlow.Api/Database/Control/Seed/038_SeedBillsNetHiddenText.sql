-- ============================================================================
-- Posted bills list (D21): with the cash hidden, the server leaves out net payable too (net payable minus the other
-- modes is the cash); the strip shows this in its place. Client text. English only for now.
-- Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING.
-- ============================================================================

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES ('BILLS_NET_HIDDEN', 'CASH', 'CLIENT', 'INFO', 'INLINE')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, message_text)
VALUES ('BILLS_NET_HIDDEN', 'en', 'Shown once the day is closed')
ON CONFLICT (message_code, lang_code) DO NOTHING;

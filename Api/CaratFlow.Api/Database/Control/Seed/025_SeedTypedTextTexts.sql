-- ============================================================================
-- B3e "typed text is never silently ignored": the bill's Add button and its notice after F9 / F10 added a typed
-- tag, and the two new cf-lookup messages (several matches, no answer). English only for now.
-- Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING, and one guarded UPDATE (see 3).
-- ============================================================================

-- 1. cf-lookup (every lookup): what is shown under the field when leaving it did not resolve the text
INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES ('LOOKUP_CHOOSE',    'COMMON', 'CLIENT', 'ERROR', 'INLINE'),
       ('LOOKUP_NO_ANSWER', 'COMMON', 'CLIENT', 'ERROR', 'INLINE')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
VALUES ('LOOKUP_CHOOSE',    'en', NULL, 'Choose one from the list'),
       ('LOOKUP_NO_ANSWER', 'en', NULL, 'No answer from the server. Try again, or press F2 to search.')
ON CONFLICT (message_code, lang_code) DO NOTHING;

-- 2. The billing counter
INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES ('BILL_SCAN_ADD',        'SALES', 'CLIENT', 'INFO', 'INLINE'),
       ('BILL_TAG_ADDED_CHECK', 'SALES', 'CLIENT', 'INFO', 'INLINE')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
VALUES ('BILL_SCAN_ADD',        'en', NULL, 'Add'),
       ('BILL_TAG_ADDED_CHECK', 'en', NULL, 'Tag {{tagNo}} was added. Check the bill and press {{key}} again.')
ON CONFLICT (message_code, lang_code) DO NOTHING;

-- 3. The scan box hint no longer says "then Enter" (there is an Add button, and leaving the box adds too).
--    021 inserts the old text with DO NOTHING, so the new text needs an UPDATE. It changes only the old seed text:
--    a text the owner edited is left alone, and a second run changes nothing.
UPDATE core.app_message_translations
SET message_text = 'Scan or type a tag number'
WHERE message_code = 'BILL_SCAN_HINT' AND lang_code = 'en' AND message_text = 'Tag number, then Enter';

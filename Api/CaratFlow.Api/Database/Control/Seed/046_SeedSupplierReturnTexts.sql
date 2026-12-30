-- ============================================================================
-- Goods returned to suppliers, their credit notes, money back (D27 step 3, client migration 135).
-- Hindi and Gujarati are in Translations/*.csv (seeds 900, 901).
-- Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING.
-- ============================================================================
CREATE TEMP TABLE tmp_return_texts (code VARCHAR(80) PRIMARY KEY, scope VARCHAR(10) NOT NULL, severity VARCHAR(10) NOT NULL,
                                    display_type VARCHAR(10) NOT NULL, caption TEXT NOT NULL) ON COMMIT DROP;
INSERT INTO tmp_return_texts (code, scope, severity, display_type, caption)
VALUES
    ('SUPPLIER_RETURN_INVALID', 'SERVER', 'ERROR', 'DIALOG', 'This return could not be saved. Look at the pieces again. Nothing was saved.'),
    ('SUPPLIER_RETURN_NO_PIECES', 'SERVER', 'ERROR', 'INLINE', 'So much is not left on this bill line. Look at the bill again.'),
    ('SUPPLIER_SHARE_CHANGED', 'SERVER', 'ERROR', 'DIALOG', 'A piece''s share of its bill has changed since it was shown. Look at the amounts again. Nothing was saved.'),
    ('SUPPLIER_RETURN_REASON', 'SERVER', 'ERROR', 'INLINE', 'Say why.'),
    ('CREDIT_NOTE_EXISTS', 'SERVER', 'ERROR', 'DIALOG', 'The supplier''s credit note is entered for this return. Withdraw it first.'),
    ('MONEY_BACK_TOO_MUCH', 'SERVER', 'ERROR', 'INLINE', 'The supplier holds no more than ₹{{advance}} of the shop''s money.'),
    ('MONEY_BACK_CASH_LIMIT', 'SERVER', 'ERROR', 'INLINE', 'Cash from one person in a day must stay below ₹{{limit}}. Already taken today, as a customer or a supplier: ₹{{earlier}}; now ₹{{cash}} more. Take the rest by UPI, bank or cheque.'),
    ('SUPPLIER_KIND_ADVANCE', 'BOTH', 'INFO', 'INLINE', 'the advance of this supplier'),
    ('RETURN_ABOVE_SHARE', 'SERVER', 'ERROR', 'INLINE', 'At most ₹{{most}}: that is this piece''s share of its bill.'),
    ('RETURN_NOTHING', 'SERVER', 'ERROR', 'INLINE', 'A return needs at least one piece and an amount above 0.'),
    ('RETURN_TAG_UNKNOWN', 'SERVER', 'ERROR', 'INLINE', '{{no}}: there is no such piece in this branch.'),
    ('RETURN_TAG_SOLD', 'SERVER', 'ERROR', 'INLINE', '{{no}} is sold. A sold piece can''t go back to its supplier.'),
    ('RETURN_TAG_REMOVED', 'SERVER', 'ERROR', 'INLINE', '{{no}} was taken out of the stock before.'),
    ('RETURN_TAG_SENT_BACK', 'SERVER', 'ERROR', 'INLINE', '{{no}} already went back with {{doc}}.'),
    ('RETURN_TAG_NO_SUPPLIER', 'SERVER', 'ERROR', 'INLINE', '{{no}} has no supplier. Enter the supplier on the tag first.'),
    ('RETURN_TAG_OTHER_SUPPLIER', 'SERVER', 'ERROR', 'INLINE', '{{no}} is from another supplier: {{supplier}}.'),
    ('RETURN_TAG_OTHER_BRANCH_BILL', 'SERVER', 'ERROR', 'INLINE', 'The bill of {{no}} was entered in another branch. Transfer the piece there first; it goes back from there.'),
    ('RETURN_TAG_CHANGED', 'SERVER', 'ERROR', 'INLINE', '{{no}} was changed since it was scanned. Remove the row and scan it again.'),
    ('RETURN_HUID_IN_STOCK', 'SERVER', 'ERROR', 'DIALOG', 'HUID {{huid}} is in stock again under tag {{tagNo}}. The same piece can''t be there twice, so this return can''t be taken back.'),
    ('RETURN_HUID_IN_STOCK_OTHER_BRANCH', 'SERVER', 'ERROR', 'DIALOG', 'HUID {{huid}} is in stock in another branch under another tag, so this return can''t be taken back.'),
    ('CREDIT_NOTE_PAPER', 'SERVER', 'ERROR', 'INLINE', 'Enter the number or the date of the supplier''s written confirmation.'),
    ('SUMMARY_SUPPLIER_RETURN', 'BOTH', 'INFO', 'INLINE', 'Goods sent back to a supplier: {{no}}, {{pieces}} pcs, {{weight}} g, {{amount}}, by {{by}}{{more}}'),
    ('SUMMARY_RETURNS_TOTAL', 'BOTH', 'INFO', 'INLINE', 'Goods sent back to suppliers: returns {{count}}, {{pieces}} pcs, {{weight}} g, {{amount}}{{more}}'),
    ('SUMMARY_PART_WEIGHED_LESS', 'BOTH', 'INFO', 'INLINE', 'weighed {{weight}} g less than tag or bill'),
    ('SUMMARY_PART_WEIGHED_MORE', 'BOTH', 'INFO', 'INLINE', 'weighed {{weight}} g more than tag or bill'),
    ('SUMMARY_PART_BELOW_SHARE', 'BOTH', 'INFO', 'INLINE', '{{amount}} less than paid for them'),
    ('SUMMARY_SHORT_SUPPLY', 'BOTH', 'INFO', 'INLINE', 'Claimed as never received: {{no}}, {{pieces}} pcs, {{weight}} g, {{amount}}, by {{by}}'),
    ('SUMMARY_SHORT_TOTAL', 'BOTH', 'INFO', 'INLINE', 'Claimed as never received: claims {{count}}, {{pieces}} pcs, {{weight}} g, {{amount}}'),
    ('SUMMARY_RETURN_TAKEN_BACK', 'BOTH', 'INFO', 'INLINE', 'Return {{first}} undone with {{no}}: {{pieces}} pcs, {{amount}}, by {{by}}'),
    ('SUMMARY_CREDIT_NOTE_DIFFERS', 'BOTH', 'INFO', 'INLINE', 'Credit note for return {{no}} differs: {{amount}}, ours {{ours}}, entered by {{by}}'),
    ('SUMMARY_CREDIT_NOTE_WITHDRAWN', 'BOTH', 'INFO', 'INLINE', 'Credit note for return {{no}} withdrawn: {{amount}}, by {{by}}'),
    ('SUMMARY_CREDIT_NOTES', 'BOTH', 'INFO', 'INLINE', 'Credit notes from suppliers: {{count}}, {{amount}}'),
    ('SUMMARY_RETURNS_WAITING', 'BOTH', 'INFO', 'INLINE', 'Returns waiting 30 days or more for a credit note: {{count}}, {{amount}}, the oldest {{days}} days'),
    ('SUMMARY_MONEY_BACK', 'BOTH', 'INFO', 'INLINE', 'Money back from suppliers: {{list}}'),
    ('SUMMARY_MONEY_BACK_CORRECTED', 'BOTH', 'INFO', 'INLINE', 'Money back from a supplier {{first}} undone with {{no}}: {{list}}, by {{by}}'),
    ('PURCHASE_HAS_RETURNS', 'SERVER', 'ERROR', 'DIALOG', 'Pieces of this bill went back to the supplier, so it can''t be cancelled. Take that return back first.');

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
SELECT code, 'PURCHASE', scope, severity, display_type FROM tmp_return_texts
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, message_text)
SELECT code, 'en', caption FROM tmp_return_texts
ON CONFLICT (message_code, lang_code) DO NOTHING;

-- A tag can also be back at its supplier (135). Only the seeded text is changed: one the owner edited is left alone.
UPDATE core.app_message_translations SET message_text = 'This tag is sold, removed or back at its supplier. Its record stays as it is.'
WHERE message_code = 'TAG_NOT_EDITABLE' AND lang_code = 'en' AND message_text = 'This tag is sold or removed. Its record stays as it is.';

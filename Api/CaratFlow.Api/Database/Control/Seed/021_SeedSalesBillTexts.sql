-- ============================================================================
-- Billing counter (sales/bill) and held bills: UI texts, plus the text of the general NOT_FOUND message.
-- Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING.
-- ============================================================================

-- 1. Server messages
INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES ('NOT_FOUND', 'COMMON', 'SERVER', 'ERROR', 'TOAST'),
       ('INVOICE_SAVE_KEY_OTHER_BRANCH', 'SALES', 'SERVER', 'ERROR', 'INLINE')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
VALUES ('NOT_FOUND', 'en', NULL, 'This record doesn''t exist, or it belongs to another branch.'),
       ('INVOICE_SAVE_KEY_OTHER_BRANCH', 'en', NULL, 'This bill was already saved at another branch. Start the next bill and scan the items again.')
ON CONFLICT (message_code, lang_code) DO NOTHING;

-- 2. UI texts
CREATE TEMP TABLE tmp_bill_texts (code VARCHAR(100) PRIMARY KEY, caption TEXT NOT NULL) ON COMMIT DROP;

INSERT INTO tmp_bill_texts (code, caption) VALUES
    -- menu
    ('MENU_GROUP_SALES',            'Sales'),
    ('MENU_BILL_HINT',              'Scan, customer, old gold, payment, post'),
    -- screen
    ('BILL_TITLE',                  'Bill'),
    ('BILL_TITLE_NO',               'Bill {{no}}'),
    ('BILL_STATUS_NEW',             'New'),
    ('BILL_STATUS_HELD',            'Held'),
    ('BILL_STATUS_POSTED',          'Posted'),
    ('BILL_STATUS_VOID',            'Void'),
    ('BILL_READ_ONLY',              'You can look at bills, but not make them.'),
    ('BILL_UNSAVED',                'Not held yet'),
    ('BILL_SAVING',                 'Saving…'),
    ('BILL_POSTING',                'Posting…'),
    -- actions
    ('BILL_HOLD',                   'Hold'),
    ('BILL_POST',                   'Post'),
    ('BILL_NEXT',                   'Next bill'),
    ('BILL_FILL_DUE',               'Fill due'),
    ('BILL_REMOVE_LINE',            'Remove line'),
    ('BILL_RETRY',                  'Try again'),
    ('BILL_BACK',                   'Back'),
    -- scan
    ('BILL_SCAN',                   'Scan'),
    ('BILL_SCAN_HINT',              'Tag number, then Enter'),
    ('BILL_SCANS_WAITING',          '{{n}} waiting'),
    ('BILL_SCAN_NO_ANSWER',         'No answer from the server. {{n}} scans are kept: press Enter to try again.'),
    ('BILL_ALREADY_ON_BILL',        'Tag {{tagNo}} is already on this bill.'),
    ('BILL_TAG_NOT_IN_STOCK',       'Tag {{tagNo}} can''t be sold. Its status is: {{status}}.'),
    -- customer
    ('BILL_CUSTOMER',               'Customer'),
    ('BILL_PARTY',                  'Party'),
    ('BILL_PARTY_HINT',             'Name, phone or code. Leave empty for a walk-in.'),
    ('BILL_CUST_NAME',              'Name'),
    ('BILL_CUST_PHONE',             'Phone'),
    ('BILL_CUST_ADDRESS',           'Address'),
    ('BILL_CUST_STATE',             'State'),
    ('BILL_CUST_GSTIN',             'GSTIN'),
    ('BILL_WALK_IN',                'Walk-in customer'),
    -- lines
    ('BILL_LINES',                  'Items'),
    ('BILL_LINE',                   'Line'),
    ('BILL_TAG',                    'Tag'),
    ('BILL_PURITY',                 'Purity'),
    ('BILL_GROSS_WT',               'Gross'),
    ('BILL_STONE_WT',               'Stone'),
    ('BILL_NET_WT',                 'Net'),
    ('BILL_RATE',                   'Rate/g'),
    ('BILL_MAKING',                 'Making'),
    ('BILL_STONES',                 'Stones'),
    ('BILL_DISCOUNT',               'Discount'),
    ('BILL_LINE_TOTAL',             'Total'),
    ('BILL_TAG_REPRICED',           'Tag {{tagNo}} was changed after it was scanned. Its line now has the new details: check it.'),
    ('BILL_REMOVE_UNAVAILABLE',     'Remove the tags that are not in stock'),
    -- old gold
    ('BILL_OLD_GOLD',               'Old gold'),
    ('BILL_GOLD_DESCRIPTION',       'Description'),
    ('BILL_METAL',                  'Metal'),
    ('BILL_LESS_WT',                'Less'),
    ('BILL_TOUCH',                  'Touch %'),
    ('BILL_FINE_WT',                'Fine'),
    ('BILL_AMOUNT',                 'Amount'),
    -- payments
    ('BILL_PAYMENTS',               'Payments'),
    ('BILL_PAY_MODE',               'Mode'),
    ('BILL_PAY_REFERENCE',          'Reference'),
    ('PAY_MODE_CASH',               'Cash'),
    ('PAY_MODE_CARD',               'Card'),
    ('PAY_MODE_UPI',                'UPI'),
    ('PAY_MODE_BANK',               'Bank transfer'),
    ('PAY_MODE_CHEQUE',             'Cheque'),
    ('BILL_CASH',                   'Cash'),
    ('BILL_CASH_RECEIVED',          'Cash received'),
    ('BILL_CHANGE',                 'Change to give back'),
    ('BILL_SHORT_BY',               'Short by'),
    ('BILL_NO_PAYMENT',             'No payment'),
    -- totals
    ('BILL_TOTALS',                 'Totals'),
    ('BILL_EMPTY',                  'Scan a tag to start.'),
    ('BILL_UPDATING',               'Updating…'),
    ('BILL_TAXABLE',                'Taxable'),
    ('BILL_CGST',                   'CGST'),
    ('BILL_SGST',                   'SGST'),
    ('BILL_IGST',                   'IGST'),
    ('BILL_INVOICE_TOTAL',          'Invoice total'),
    ('BILL_LESS_OLD_GOLD',          'Less old gold'),
    ('BILL_ROUND_OFF',              'Round-off'),
    ('BILL_NET_PAYABLE',            'Net payable'),
    ('BILL_PAID',                   'Paid'),
    ('BILL_DUE',                    'Still due'),
    ('BILL_OVERPAID',               'Overpaid by'),
    ('BILL_TO_CHECK',               'To check: {{n}}'),
    -- banners
    ('BILL_RATE_NOT_TODAY',         'No rate was entered today: this bill uses the last one. Check it before you post.'),
    ('BILL_STATE_ASSUMED',          'No state given: GST is worked out for this branch''s own state.'),
    ('BILL_PAN_WALK_IN',            'Hold the bill, add the customer with PAN, then reopen it.'),
    ('BILL_PAN_PARTY',              'Hold the bill, add the PAN to this customer''s record, then reopen it.'),
    ('BILL_HELD_PRICE',             'Net payable was ₹{{held}} when the bill was held. At today''s rate it is ₹{{now}}.'),
    ('BILL_PRICE_CHANGED_TITLE',    'The price changed. Nothing was posted.'),
    ('BILL_PRICE_CHANGED_BODY',     'Net payable was ₹{{oldNet}}, now it is ₹{{newNet}}. Tell the customer, accept the new price and correct the payment.'),
    ('BILL_ACCEPT_PRICE',           'Accept new price'),
    -- post and hold
    ('BILL_POST_ASK',               'Post ₹{{net}}?'),
    ('BILL_POST_AGAIN',             'Post'),
    ('BILL_POSTED',                 'Posted. Invoice number'),
    ('BILL_CHANGE_GIVEN',           'Received ₹{{received}}. Give back ₹{{change}}.'),
    ('BILL_HELD',                   'Bill held. You can open it again from the held bills.'),
    ('BILL_HELD_POST_NOW',          'Bill held. Press {{key}} to post it.'),
    ('BILL_ALREADY_POSTED',         'This bill was already posted, as shown.'),
    ('BILL_SAVED_DIFFERENT',        'This bill had already been held as shown here. Your last changes were not saved: make them again.'),
    ('BILL_STOP_DUE',               '₹{{amount}} is still due. Enter the payment, then post.'),
    ('BILL_STOP_OVERPAID',          'Overpaid by ₹{{amount}}. Correct the payments, then post.'),
    ('BILL_STOP_OLD_GOLD',          'The old gold is worth ₹{{amount}} more than the bill. Add items or take less old gold.'),
    -- leaving while a post or save has no answer yet
    ('BILL_LEAVE_TITLE',            'Leave this bill?'),
    ('BILL_LEAVE_POST',             'This bill may still be posted. Check it before you make it again.'),
    ('BILL_LEAVE_SAVE',             'This bill may still be held. Look in the held bills before you make it again.'),
    ('BILL_LEAVE',                  'Leave'),
    ('BILL_STAY',                   'Stay'),
    -- no answer
    ('BILL_NO_ANSWER',              'No answer from the server. Check the connection and try again.'),
    ('BILL_NO_PRICE',               'No answer from the server, so the totals may be old. The bill can''t be posted until it is priced.'),
    ('BILL_SAVE_UNKNOWN_TITLE',     'This bill may have been saved'),
    ('BILL_SAVE_NEW_UNKNOWN',       'No answer from the server. Try again: a bill is never held twice.'),
    ('BILL_TRYING_AGAIN',           'No answer, trying again ({{n}} of {{of}})'),
    ('BILL_SAVE_AGAIN',             'The held copy of this bill was deleted meanwhile. Press {{key}} to hold it again.'),
    ('BILL_SAVE_CHECK',             'The connection was lost while saving. Try again to see whether the bill was saved.'),
    ('BILL_NOT_SAVED',              'The bill was not saved: the connection was lost. Save it again.'),
    ('BILL_CHANGED_ELSEWHERE',      'Your changes were not saved: someone else changed this bill meanwhile. Open it again from the held bills.'),
    ('BILL_POST_UNKNOWN_TITLE',     'This bill may already be posted'),
    ('BILL_POST_UNKNOWN',           'No answer from the server. Try again: a bill is never posted twice.'),
    -- held bills
    ('HELD_TITLE',                  'Held bills'),
    ('HELD_CUSTOMER',               'Customer'),
    ('HELD_ITEMS',                  'Items'),
    ('HELD_TIME',                   'Saved'),
    ('HELD_BY',                     'By'),
    ('HELD_OPEN',                   'Open'),
    ('HELD_CLOSE',                  'Close'),
    ('HELD_DELETE',                 'Delete'),
    ('HELD_KEEP',                   'Keep'),
    ('HELD_DELETE_TITLE',           'Delete this held bill?'),
    ('HELD_DELETE_MESSAGE',         'It can''t be brought back. Its tags stay in stock.'),
    ('HELD_IS_OPEN',                'This bill is open on the screen. Start the next bill first, then delete it.');

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
SELECT code, 'SALES', 'CLIENT', 'INFO', 'INLINE'
FROM tmp_bill_texts
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
SELECT code, 'en', NULL, caption FROM tmp_bill_texts
ON CONFLICT (message_code, lang_code) DO NOTHING;

DROP TABLE IF EXISTS tmp_bill_texts;

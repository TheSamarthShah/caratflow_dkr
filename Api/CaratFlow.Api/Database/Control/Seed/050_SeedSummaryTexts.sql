-- ============================================================================
-- The owner's evening summary (D23): its page, its settings, and the lines the message is made of.
-- ENGLISH ONLY: needs Hindi (hi) and Gujarati (gu), also the lines of the message.
-- {{list}} = the line's parts joined by ", "; {{more}} = the same in brackets, or nothing. No plurals on purpose ("Bills: 1").
-- Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING.
-- ============================================================================

-- 1. Errors.
INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES ('SUMMARY_FINAL',               'SUMMARY', 'SERVER', 'ERROR', 'DIALOG'),
       ('SUMMARY_SETTINGS_OWNER_ONLY', 'SUMMARY', 'SERVER', 'ERROR', 'DIALOG'),
       ('SUMMARY_PHONE_INVALID',       'SUMMARY', 'SERVER', 'ERROR', 'INLINE'),
       ('SUMMARY_PHONE_MISMATCH',      'SUMMARY', 'SERVER', 'ERROR', 'INLINE'),
       ('SUMMARY_TIME_INVALID',        'SUMMARY', 'SERVER', 'ERROR', 'INLINE'),
       ('SUMMARY_CANNOT_SEND',         'SUMMARY', 'SERVER', 'ERROR', 'INLINE'),
       ('USER_SYSTEM_FIXED',           'USER',    'SERVER', 'ERROR', 'DIALOG')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, message_text)
VALUES ('SUMMARY_FINAL',               'en', 'A day summary never changes. What comes later is in the next one.'),
       ('SUMMARY_SETTINGS_OWNER_ONLY', 'en', 'Only the owner can change the summary settings.'),
       ('SUMMARY_PHONE_INVALID',       'en', 'Enter an Indian mobile number with 10 digits.'),
       ('SUMMARY_PHONE_MISMATCH',      'en', 'The two numbers are not the same. Type your number again.'),
       ('SUMMARY_TIME_INVALID',        'en', 'Choose a time between 12:00 and 23:55.'),
       ('SUMMARY_CANNOT_SEND',         'en', 'This server can''t send messages yet, so sending can''t be switched on. The summary is on the page every evening.'),
       ('USER_SYSTEM_FIXED',           'en', 'This is not a person but a part of CaratFlow. It can''t be changed and nobody can sign in with it.')
ON CONFLICT (message_code, lang_code) DO NOTHING;

-- 2. Captions and lines.
CREATE TEMP TABLE tmp_summary_texts (code VARCHAR(80) PRIMARY KEY, scope VARCHAR(10) NOT NULL, caption TEXT NOT NULL) ON COMMIT DROP;
INSERT INTO tmp_summary_texts (code, scope, caption)
VALUES
    -- the message only
    ('SUMMARY_HEAD',               'SERVER', '{{branch}}, {{day}}, up to {{at}}'),
    ('SUMMARY_LATE_LINE',          'SERVER', 'Late ({{days}}): {{line}}'),
    ('SUMMARY_MORE',               'SERVER', 'More on the summary page: {{count}}'),
    -- lines, for the message and the page
    ('SUMMARY_PREV_GIVEN_UP',      'BOTH', 'The message for {{day}} could not be sent. That summary is on the page.'),
    ('SUMMARY_PREV_UNKNOWN',       'BOTH', 'It is not certain that the message for {{day}} arrived. That summary is on the page.'),
    ('SUMMARY_PREV_WAITING',       'BOTH', 'The message for {{day}} has not been sent yet. That summary is on the page.'),
    ('SUMMARY_PREV_MISSED',        'BOTH', 'There was no message for {{day}}: the server was off. That summary is on the page.'),
    ('SUMMARY_NOT_CLOSED',         'BOTH', 'The day is NOT closed: cash moved and nobody counted it.'),
    ('SUMMARY_COUNTED_NOT_CLOSED', 'BOTH', 'The day is NOT closed. The cash was counted, difference {{amount}}.'),
    ('SUMMARY_CLOSED_SHORT',       'BOTH', 'Cash at closing: {{amount}} MISSING{{more}}'),
    ('SUMMARY_CLOSED_OVER',        'BOTH', 'Cash at closing: {{amount}} TOO MUCH{{more}}'),
    ('SUMMARY_CLOSED_EVEN',        'BOTH', 'Cash at closing: no difference{{more}}'),
    ('SUMMARY_PART_COUNTED',       'BOTH', 'counted {{times}} times, first difference {{first}}'),
    ('SUMMARY_PART_LATE_CASH',     'BOTH', '{{amount}} came after the closing before'),
    ('SUMMARY_PART_SINCE',         'BOTH', 'covers the days from {{day}}'),
    ('SUMMARY_NOTHING_TO_CLOSE',   'BOTH', 'Cash: nothing to close.'),
    ('SUMMARY_VOID',               'BOTH', 'Voided: bill {{no}} of {{date}}, {{amount}}, by {{by}}'),
    ('SUMMARY_DISCOUNT',           'BOTH', 'Discount: {{amount}} on bill {{no}}, by {{by}}'),
    ('SUMMARY_COUNT_MISSING',      'BOTH', 'Stock count {{no}}: pieces missing: {{pieces}} ({{weight}} g)'),
    ('SUMMARY_COUNT_CANCELLED',    'BOTH', 'Stock count {{no}} was cancelled by {{by}}'),
    ('SUMMARY_COUNT_COMPLETE',     'BOTH', 'Stock count {{no}}: nothing missing.'),
    ('SUMMARY_NO_SALES',           'BOTH', 'No sales.'),
    ('SUMMARY_SALES',              'BOTH', 'Sales: {{amount}}, bills: {{bills}}{{more}}'),
    ('SUMMARY_RECEIVED',           'BOTH', 'Received: {{list}}'),
    ('SUMMARY_REFUNDED',           'BOTH', 'Paid back for voids: {{list}}'),
    ('SUMMARY_OLD_GOLD',           'BOTH', 'Old metal taken in: {{amount}}{{more}}'),
    ('SUMMARY_ESTIMATES',          'BOTH', 'Estimates: {{made}}, never billed: {{open}}'),
    ('SUMMARY_PART_CASH',          'BOTH', 'cash {{amount}}'),
    ('SUMMARY_PART_CARD',          'BOTH', 'card {{amount}}'),
    ('SUMMARY_PART_UPI',           'BOTH', 'UPI {{amount}}'),
    ('SUMMARY_PART_BANK',          'BOTH', 'bank {{amount}}'),
    ('SUMMARY_PART_CHEQUE',        'BOTH', 'cheque {{amount}}'),
    ('SUMMARY_PART_GOLD',          'BOTH', 'gold {{weight}} g'),
    ('SUMMARY_PART_SILVER',        'BOTH', 'silver {{weight}} g'),
    ('SUMMARY_PART_PLATINUM',      'BOTH', 'platinum {{weight}} g'),
    -- the page
    ('SUMMARY_TITLE',              'CLIENT', 'Day summary'),
    ('MENU_SUMMARY_HINT',          'CLIENT', 'The day in a few lines, what needs attention first'),
    ('SUMMARY_PREVIOUS_DAY',       'CLIENT', 'Previous day'),
    ('SUMMARY_NEXT_DAY',           'CLIENT', 'Next day'),
    ('SUMMARY_SECTION_ATTENTION',  'CLIENT', 'Needs attention'),
    ('SUMMARY_SECTION_LATE',       'CLIENT', 'Came after its own summary ({{days}})'),
    ('SUMMARY_SECTION_DAY',        'CLIENT', 'The day'),
    ('SUMMARY_WRITTEN_CLOSED',     'CLIENT', 'Written {{at}}, when the day was closed. What came later is in the next summary.'),
    ('SUMMARY_WRITTEN_TIME',       'CLIENT', 'Written {{at}}: nobody had closed the day by then. What came later is in the next summary.'),
    ('SUMMARY_WRITTEN_LATER',      'CLIENT', 'Written {{at}}, after the day was over: the server was not running that evening.'),
    ('SUMMARY_NOT_YET',            'CLIENT', 'This summary is not written yet. It comes when the day is closed, or at {{at}} if nobody closes it.'),
    ('SUMMARY_OVERDUE',            'CLIENT', 'This summary should be here already. If it is still missing in a few minutes, something is wrong with the server.'),
    ('SUMMARY_NONE',               'CLIENT', 'There is no summary for this day.'),
    ('SUMMARY_VOID_REASON',        'CLIENT', 'Reason: {{reason}}'),
    ('SUMMARY_LOAD_FAILED',        'CLIENT', 'The summary could not be loaded. Check the connection and try again.'),
    ('SUMMARY_MESSAGE',            'CLIENT', 'Message to the owner'),
    ('SUMMARY_MESSAGE_WAITING',    'CLIENT', 'Not sent yet. Tries: {{tries}}, next one {{at}}.'),
    ('SUMMARY_MESSAGE_SENDING',    'CLIENT', 'Being sent now.'),
    ('SUMMARY_MESSAGE_SENT',       'CLIENT', 'Sent {{at}}.'),
    ('SUMMARY_MESSAGE_GIVEN_UP',   'CLIENT', 'NOT SENT. Given up {{at}} after a day of trying. Tries: {{tries}}.'),
    ('SUMMARY_MESSAGE_UNKNOWN',    'CLIENT', 'Not certain whether it arrived. It is not repeated, so that you never get it twice.'),
    ('SUMMARY_MESSAGE_OFF',        'CLIENT', 'Sending is switched off. The summary is only on this page.'),
    ('SUMMARY_MESSAGE_NONE',       'CLIENT', 'No message was made for this day.'),
    ('SUMMARY_MESSAGE_TEXT',       'CLIENT', 'Show the text'),
    -- the settings
    ('SUMMARY_SETTINGS_TITLE',     'CLIENT', 'Day summary settings'),
    ('MENU_SUMMARY_SETTINGS_HINT', 'CLIENT', 'When the summary comes, and whether it is sent to your phone'),
    ('SUMMARY_SETTINGS_BRANCH',    'CLIENT', 'These settings are for this branch only.'),
    ('SUMMARY_SEND_AT',            'CLIENT', 'Latest time'),
    ('SUMMARY_SEND_AT_HINT',       'CLIENT', 'If nobody has closed the day by then, the summary is written anyway. 12:00 to 23:55.'),
    ('SUMMARY_DISCOUNT_LIMIT',     'CLIENT', 'Show discounts above (₹ per bill)'),
    ('SUMMARY_SEND_ON',            'CLIENT', 'Send the summary to my phone every evening'),
    ('SUMMARY_PHONE',              'CLIENT', 'My mobile number'),
    ('SUMMARY_PHONE_HINT',         'CLIENT', 'Your own number, never a staff member''s: this message shows the shop''s figures.'),
    ('SUMMARY_PHONE_AGAIN',        'CLIENT', 'My mobile number again'),
    ('SUMMARY_PHONE_AGAIN_HINT',   'CLIENT', 'Only when you change the number.'),
    ('SUMMARY_PRIVACY',            'CLIENT', 'If you switch this on, the shop''s figures and the names of your staff leave this server and go to WhatsApp (the company Meta). Customers'' names, phone numbers and PAN are never sent.'),
    ('SUMMARY_SILENCE',            'CLIENT', 'A message comes every evening, also after a day without sales. If none comes, something is wrong: the server is off, has no internet, or the message failed. Then open the day summary, or call the shop.'),
    ('SUMMARY_CANNOT_SEND_YET',    'CLIENT', 'This server can''t send messages yet. The summary is on the page every evening.'),
    ('SUMMARY_SAVED',              'CLIENT', 'Settings saved.'),
    ('SUMMARY_SAVE_UNKNOWN',       'CLIENT', 'No answer from the server, so it is not certain that the settings were saved. Open this page again to see them.'),
    ('AUDIT_TABLE_SUMMARY_SETTING','CLIENT', 'Day summary settings');

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
SELECT code, 'SUMMARY', scope, 'INFO', 'INLINE' FROM tmp_summary_texts
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, message_text)
SELECT code, 'en', caption FROM tmp_summary_texts
ON CONFLICT (message_code, lang_code) DO NOTHING;

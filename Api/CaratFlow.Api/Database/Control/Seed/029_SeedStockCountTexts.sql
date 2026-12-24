-- ============================================================================
-- Stock counts (D20, client migration 119): server messages, the scanning screen, the list, the result and its print.
-- English only for now. Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING.
-- ============================================================================

-- 1. Server messages
INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES ('STOCK_COUNT_FINAL',           'INVENTORY', 'SERVER', 'ERROR', 'DIALOG'),
       ('STOCK_COUNT_NOT_OPEN',        'INVENTORY', 'SERVER', 'ERROR', 'DIALOG'),
       ('STOCK_COUNT_APPEND_ONLY',     'INVENTORY', 'SERVER', 'ERROR', 'DIALOG'),
       ('STOCK_COUNT_ALREADY_OPEN',    'INVENTORY', 'SERVER', 'ERROR', 'DIALOG'),
       ('STOCK_COUNT_ENDED',           'INVENTORY', 'SERVER', 'ERROR', 'DIALOG'),
       ('STOCK_COUNT_REASON_REQUIRED', 'INVENTORY', 'SERVER', 'ERROR', 'INLINE')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
VALUES ('STOCK_COUNT_FINAL', 'en', 'Not allowed', 'A stock count that has ended never changes, and no count is deleted. Start a new count.'),
       ('STOCK_COUNT_NOT_OPEN', 'en', 'Count has ended', 'This stock count has ended, so nothing more can be scanned into it.'),
       ('STOCK_COUNT_APPEND_ONLY', 'en', 'Not allowed', 'The scans and the result of a stock count are never changed.'),
       ('STOCK_COUNT_ALREADY_OPEN', 'en', 'A count is open', 'This branch already has an open stock count. Close or cancel it first.'),
       ('STOCK_COUNT_ENDED', 'en', 'Count has ended', 'Stock count {{no}} was ended by {{by}} at {{at}}.'),
       ('STOCK_COUNT_REASON_REQUIRED', 'en', NULL, 'Say why the count is cancelled.')
ON CONFLICT (message_code, lang_code) DO NOTHING;

-- 2. Captions and texts of the screens
CREATE TEMP TABLE tmp_stock_count_texts (code VARCHAR(100) PRIMARY KEY, caption TEXT NOT NULL) ON COMMIT DROP;

INSERT INTO tmp_stock_count_texts (code, caption) VALUES
    -- menu, titles, change history
    ('COUNT_MENU',                    'Count stock'),
    ('MENU_COUNT_HINT',               'Scan the pieces of the open stock count'),
    ('COUNTS_TITLE',                  'Stock counts'),
    ('MENU_COUNTS_HINT',              'Start a count, see what is missing'),
    ('COUNT_RESULT',                  'Stock count result'),
    ('COUNT_TITLE_NO',                'Stock count {{no}}'),
    ('AUDIT_TABLE_STOCK_COUNTS',      'Stock counts'),
    ('COUNT_WHOLE_BRANCH',            'Whole branch'),
    ('COUNT_STARTED',                 'Started {{at}} by {{by}}'),
    ('COUNT_CLOSED_AT',               'Closed {{at}} by {{by}}'),
    ('COUNT_CANCELLED_AT',            'Cancelled {{at}} by {{by}}'),
    ('COUNT_STATUS_OPEN',             'Open'),
    ('COUNT_STATUS_CLOSED',           'Closed'),
    ('COUNT_STATUS_CANCELLED',        'Cancelled'),
    ('COUNT_FROM_EARLIER_DAY',        'This count is still open from an earlier day. The longer it stays open, the less its result says. Close it soon.'),
    ('COUNT_NO_ANSWER',               'No answer from the server. Check the connection and try again: nothing is done twice.'),
    -- the scanning screen
    ('COUNT_SCAN',                    'Scan a tag'),
    ('COUNT_SCAN_FIRST',              'Scan the first piece.'),
    ('COUNT_WAITING',                 '{{n}} waiting to be sent'),
    ('COUNT_NO_CONNECTION',           'No connection. Go on scanning: the scans are kept on this PC and sent as soon as it is back.'),
    ('COUNT_KEPT',                    'Kept on this PC. The answer comes when the connection is back.'),
    ('COUNT_SEND_AGAIN',              'Send again'),
    ('COUNT_SCANNED',                 'Scanned: {{n}} (you {{mine}})'),
    ('COUNT_PROGRESS',                'Expected {{expected}} · Missing so far {{missing}} · To check {{toCheck}}'),
    ('COUNT_LAST',                    'Last 20 scans'),
    ('COUNT_SOUND',                   'Sound'),
    ('COUNT_SOUND_ON',                'Sound on'),
    ('COUNT_SOUND_OFF',               'Sound off'),
    ('COUNT_ANSWER_FOUND',            'Found'),
    ('COUNT_ANSWER_REPEAT',           'Already counted by {{by}}, {{at}}.'),
    ('COUNT_ANSWER_SOLD',             'Sold, bill no. {{no}}. Not collected yet?'),
    ('COUNT_ANSWER_REMOVED',          'Removed from stock: {{reason}}'),
    ('COUNT_ANSWER_OTHER_BRANCH',     'Belongs to another branch.'),
    ('COUNT_ANSWER_OTHER_CATEGORY',   'Not part of this count. Its category is {{category}}.'),
    ('COUNT_ANSWER_UNKNOWN',          'Unknown code. Is it a tag of this shop?'),
    ('COUNT_NOT_COUNTED',             '{{n}} scans were not counted'),
    ('COUNT_NOTED',                   'Noted'),
    ('COUNT_OTHERS_WAITING',          'Scans of {{names}} still wait on this PC. They are sent when that person signs in here and opens this page.'),
    ('COUNT_STORAGE_BLOCKED',         'This PC can''t keep scans. Don''t close or refresh this page while scans are waiting.'),
    ('COUNT_HAS_ENDED',               'Stock count {{no}} has ended.'),
    ('COUNT_NONE_START',              'No stock count is open in this branch. Start one in the list of stock counts.'),
    ('COUNT_NONE_ASK',                'No stock count is open in this branch. Ask the manager to start one.'),
    -- closing and cancelling
    ('COUNT_CLOSE',                   'Close count'),
    ('COUNT_CLOSE_ASK',               'Close stock count {{no}}? Nothing can be scanned into it afterwards.'),
    ('COUNT_CLOSE_AGAIN',             'Close now'),
    ('COUNT_CANCEL',                  'Cancel count'),
    ('COUNT_CANCEL_ASK',              'Cancel stock count {{no}}? What it found so far is kept, marked as cancelled.'),
    ('COUNT_CANCEL_AGAIN',            'Cancel the count'),
    ('COUNT_CANCEL_REASON',           'Reason'),
    ('COUNT_CHECK_PCS',               'First check that every PC shows 0 waiting to be sent. Scans that wait on another PC can''t be seen here.'),
    ('COUNT_SCANNER',                 '{{name}}: {{pieces}} pieces, last scan {{at}}'),
    ('COUNT_WAITING_FIRST',           '{{n}} scans on this PC still wait to be sent. Wait until they are sent.'),
    -- the list
    ('COUNT_ADDED_PRESS_AGAIN',       '{{code}} was added. Press F9 again.'),
    ('COUNT_CHECK_PRESS_AGAIN',       '{{code}} was sent. Read its answer below, then press F9 again.'),
    ('COUNT_LEAVE_TITLE',             'Leave with scans not sent?'),
    ('COUNT_LEAVE_WAITING',           'Some scans still wait on this PC. They are only sent when you open this page again. If the count is closed before that, they are not counted.'),
    ('COUNT_START',                   'Start count'),
    ('COUNT_START_NOW',               'Start now'),
    ('COUNT_START_HINT',              'Selling can go on during the count. Each branch has one open count, and everyone scans into it.'),
    ('COUNT_CATEGORY',                'Category'),
    ('COUNT_CATEGORY_HINT',           'Empty = the whole branch'),
    ('COUNT_RELOAD',                  'Reload'),
    ('COUNTS_EMPTY',                  'No stock counts yet.'),
    ('COUNT_NO',                      'No.'),
    ('COUNT_STATUS',                  'Status'),
    ('COUNT_STARTED_AT',              'Started'),
    ('COUNT_STARTED_BY',              'Started by'),
    ('COUNT_ENDED_AT',                'Ended'),
    ('COUNT_ENDED_BY',                'Ended by'),
    ('COUNT_NOTE',                    'Note'),
    -- the result
    ('COUNT_OPEN_NOW',                'This count is still open. These are its numbers right now.'),
    ('COUNT_OPEN_WAIT',               'This count is still open. Its result is shown here once it is closed.'),
    ('COUNT_PIECES',                  'Pieces'),
    ('COUNT_EXPECTED',                'Expected'),
    ('COUNT_NO_DETAILS',              'Unknown or other branch'),
    ('COUNT_GROUPS',                  'Groups'),
    ('COUNT_GROUP_FOUND',             'Found'),
    ('COUNT_GROUP_MISSING',           'Missing'),
    ('COUNT_GROUP_TO_CHECK',          'To check'),
    ('COUNT_GROUP_UNEXPECTED',        'Unexpected'),
    ('COUNT_GROUP_LEFT',              'Left during the count'),
    ('COUNT_GROUP_TYPED',             'Typed'),
    ('COUNT_GROUP_MOVED',             'Found, moved'),
    ('COUNT_FOUND_MARKED',            'Found, but typed or moved'),
    ('COUNT_GROUP_EMPTY',             'No pieces in this group.'),
    ('COUNT_OPEN_PIECE_HINT',         'Enter opens the piece. A count changes no stock: a missing piece is removed there by hand, after a search.'),
    ('COUNT_REMOVE_REASON',           'Missing at stock count {{no}} ({{date}})'),
    ('COUNT_LAST_MOVEMENT',           'Last movement'),
    ('COUNT_ESTIMATES',               'Estimates never billed'),
    ('COUNT_SCANNED_BY',              'Scanned'),
    ('COUNT_TYPED',                   'Typed, not scanned.'),
    ('COUNT_SINCE',                   'Since the count: {{what}}.'),
    ('COUNT_WHY_SOLD',                'Sold, bill no. {{no}}.'),
    ('COUNT_WHY_REMOVED',             'Removed: {{reason}}.'),
    ('COUNT_WHY_MOVED_OUT',           'Moved to another branch.'),
    ('COUNT_WHY_MOVED_IN',            'Came from another branch during the count.'),
    ('COUNT_WHY_SALE_VOID',           'Its bill was voided during the count.'),
    ('COUNT_WHY_ENTRY',               'Added during the count.'),
    ('COUNT_WHY_CATEGORY',            'Its category was changed during the count.'),
    ('COUNT_WHY_OTHER_BRANCH',        'Belongs to another branch.'),
    ('COUNT_WHY_OTHER_CATEGORY',      'Another category than this count.'),
    ('COUNT_WHY_UNKNOWN',             'Unknown code.'),
    ('COUNT_WHY_MOVED',               'Came or moved during the count.'),
    ('COUNT_MOVE_ENTRY',              'Added'),
    ('COUNT_MOVE_SALE',               'Sold'),
    ('COUNT_MOVE_SALE_VOID',          'Bill voided'),
    ('COUNT_MOVE_TRANSFER',           'Moved'),
    ('COUNT_MOVE_REMOVE',             'Removed'),
    ('COUNT_PRINT_USE_BUTTON',        'To print this result, press Print on the page (Ctrl+P).');

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
SELECT code, 'INVENTORY', 'CLIENT', 'INFO', 'INLINE' FROM tmp_stock_count_texts
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, message_text)
SELECT code, 'en', caption FROM tmp_stock_count_texts
ON CONFLICT (message_code, lang_code) DO NOTHING;

DROP TABLE IF EXISTS tmp_stock_count_texts;

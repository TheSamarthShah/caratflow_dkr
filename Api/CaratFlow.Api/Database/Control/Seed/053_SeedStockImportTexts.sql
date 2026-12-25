-- ============================================================================
-- Stock import from a CSV file (D25, client migration 125): the problems and warnings of a check, server messages, the page.
-- English only for now. Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING.
-- ============================================================================

-- 1. Texts the server resolves: errors it throws, and the lines of the problem and warning lists (ImportCodes).
CREATE TEMP TABLE tmp_stock_import_server (code VARCHAR(100) PRIMARY KEY, severity VARCHAR(20) NOT NULL, title TEXT, message TEXT NOT NULL) ON COMMIT DROP;

INSERT INTO tmp_stock_import_server (code, severity, title, message) VALUES
    ('STOCK_IMPORT_APPEND_ONLY',         'ERROR', 'Not allowed', 'An import that is stored never changes and is never deleted.'),
    ('STOCK_IMPORT_INCOMPLETE',          'ERROR', 'Not imported', 'The import and its pieces don''t agree, so nothing was stored. Check the file again.'),
    ('STOCK_IMPORT_ALREADY',             'ERROR', 'Already imported', 'These rows were already imported: import {{no}}, {{at}}, by {{by}}, {{pieces}} pieces. Nothing was imported again.'),
    ('STOCK_IMPORT_ALREADY_ELSEWHERE',   'ERROR', 'Already imported', 'These rows were already imported in another branch. Nothing was imported again.'),
    ('STOCK_IMPORT_COUNT_OPEN',          'ERROR', 'A stock count is open', 'Stock count {{no}} is open in this branch, started {{at}} by {{by}}. Close or cancel it first, then import.'),
    ('STOCK_IMPORT_CHECK_AGAIN',         'ERROR', 'Check the file again', 'Something changed since the check, for example a category, a tag number or the date. Nothing was imported. Check the file again.'),
    ('STOCK_IMPORT_NOT_FOUND',           'ERROR', 'Not found', 'This branch has no such import.'),
    -- the file
    ('STOCK_IMPORT_TOO_BIG',             'ERROR', NULL, 'The file is larger than {{mb}} MB. Split it into several files.'),
    ('STOCK_IMPORT_TOO_MANY_ROWS',       'ERROR', NULL, 'The file has more than {{max}} rows. Split it into several files.'),
    ('STOCK_IMPORT_IS_EXCEL',            'ERROR', NULL, 'This is an Excel file. In Excel choose Save as, then the format "CSV UTF-8".'),
    ('STOCK_IMPORT_NOT_UTF8',            'ERROR', NULL, 'The letters of this file can''t be read safely. In Excel choose Save as, then the format "CSV UTF-8", not "CSV" or "Unicode Text".'),
    ('STOCK_IMPORT_EMPTY',               'ERROR', NULL, 'The file has no pieces.'),
    ('STOCK_IMPORT_NO_SEPARATOR',        'ERROR', NULL, 'The first row must hold the column names of the template, separated by commas or by semicolons, never by both.'),
    ('STOCK_IMPORT_OPEN_QUOTE',          'ERROR', NULL, 'A quote (") is opened in this row and never closed. The rows after it can''t be read.'),
    ('STOCK_IMPORT_STRAY_QUOTE',         'ERROR', NULL, 'There is a quote (") in the middle of a cell. A cell with a quote needs quotes around it, and the quote inside written twice. Excel does this by itself.'),
    ('STOCK_IMPORT_COLUMN_UNKNOWN',      'ERROR', NULL, 'There is no column "{{column}}". Use the names of the template, or delete this column.'),
    ('STOCK_IMPORT_COLUMN_TWICE',        'ERROR', NULL, 'The column "{{column}}" is there twice.'),
    ('STOCK_IMPORT_COLUMN_MISSING',      'ERROR', NULL, 'The column "{{column}}" is missing.'),
    ('STOCK_IMPORT_COST_NOT_ALLOWED',    'ERROR', NULL, 'You may not enter cost prices. Delete the column "cost".'),
    ('STOCK_IMPORT_TOO_MANY_CELLS',      'ERROR', NULL, 'This row has {{cells}} cells, but there are only {{columns}} columns. A comma inside a text needs quotes around the text.'),
    -- a cell
    ('STOCK_IMPORT_LETTERS_LOST',        'ERROR', NULL, 'Only question marks: the letters were lost when the file was saved. Open the original in Excel and save it as "CSV UTF-8".'),
    ('STOCK_IMPORT_CONTROL_CHARACTER',   'ERROR', NULL, 'This cell has a character that can''t be seen, or a line break. Type the cell again.'),
    ('STOCK_IMPORT_EXCEL_CHANGED',       'ERROR', NULL, 'Excel changed this into a number or a date. Set the column to Text, type the value again and save the file.'),
    ('STOCK_IMPORT_NUMBER_COMMA',        'ERROR', NULL, 'A number with a comma can be read in two ways. Write 1234.5 with a point and no comma.'),
    ('STOCK_IMPORT_NUMBER_INVALID',      'ERROR', NULL, 'This is not a number. Write only digits and one point, for example 12.345.'),
    ('STOCK_IMPORT_DATE_INVALID',        'ERROR', NULL, 'This is not a date. Write day/month/year with four digits for the year, for example 25/12/2025.'),
    ('STOCK_IMPORT_DATE_MONTH_FIRST',    'ERROR', NULL, 'This date has the month first. Then other dates in the file may be wrong too. Write every date as day/month/year.'),
    ('STOCK_IMPORT_DATE_FUTURE',         'ERROR', NULL, 'This date is in the future.'),
    ('STOCK_IMPORT_TAG_NO_INVALID',      'ERROR', NULL, 'A tag number has 1 to 20 characters: letters A to Z, digits, and - / . but no blanks.'),
    ('STOCK_IMPORT_TAG_NO_TEST',         'ERROR', NULL, 'TEST is the code on the printer''s test label, so no piece may have it. Give this piece another number, or leave the cell empty for a new one.'),
    ('STOCK_IMPORT_TAG_NO_TOO_LARGE',    'ERROR', NULL, 'This tag number has too many digits. New numbers would have to go on after it.'),
    ('STOCK_IMPORT_TAG_NO_USED',         'ERROR', NULL, 'This tag number already belongs to a piece. Small and capital letters are the same.'),
    ('STOCK_IMPORT_TWICE',               'ERROR', NULL, 'The same value is also in row {{row}}.'),
    ('STOCK_IMPORT_MAKING_UNKNOWN',      'ERROR', NULL, 'Write PER_GRAM, PERCENT or FIXED.'),
    ('STOCK_IMPORT_UNIT_UNKNOWN',        'ERROR', NULL, 'Write CT or G.'),
    ('STOCK_IMPORT_CATEGORY_UNKNOWN',    'ERROR', NULL, 'There is no active category "{{value}}". Add it under Categories first, or correct the cell.'),
    ('STOCK_IMPORT_CATEGORY_AMBIGUOUS',  'ERROR', NULL, 'More than one category is named "{{value}}". Write its code.'),
    ('STOCK_IMPORT_PURITY_UNKNOWN',      'ERROR', NULL, 'There is no active purity "{{value}}". Write its code, or add it under Purities first.'),
    ('STOCK_IMPORT_STONE_TYPE_UNKNOWN',  'ERROR', NULL, 'There is no active stone type "{{value}}". Write its code, or add it under Stone types first.'),
    ('STOCK_IMPORT_SUPPLIER_UNKNOWN',    'ERROR', NULL, 'There is no active supplier with the code "{{value}}" for this branch.'),
    ('STOCK_IMPORT_WEIGHT_DIFFERS',      'ERROR', NULL, 'We calculate {{expected}} from the other weights of this row. Correct the row.'),
    -- warnings
    ('STOCK_IMPORT_WARN_JUMP',           'WARNING', NULL, 'Row {{row}}, tag number {{tagNo}}: your {{prefix}} numbers now stand at {{last}}. After this import new pieces go on from {{next}}, for ever. If this is a typing mistake, correct the file.'),
    ('STOCK_IMPORT_WARN_MORE_JUMPS',     'WARNING', NULL, '{{n}} more tag numbers jump like this.'),
    ('STOCK_IMPORT_WARN_ZEROS_LOST',     'WARNING', NULL, 'Tag numbers with digits only: {{n}}, for example {{tagNo}}. If your labels have zeros in front, they were lost in the spreadsheet.'),
    ('STOCK_IMPORT_WARN_NO_HUID',        'WARNING', NULL, 'Pieces without a HUID: {{n}}.'),
    ('STOCK_IMPORT_WARN_NO_PRICE',       'WARNING', NULL, 'Stones without a rate or an amount: {{n}}. They add nothing to a bill.'),
    ('STOCK_IMPORT_WARN_MAKING_DEFAULT', 'WARNING', NULL, 'Pieces that get the making charge of their category: {{n}}.'),
    ('STOCK_IMPORT_WARN_NO_DATE',        'WARNING', NULL, 'Pieces without a date, received today: {{n}}.'),
    ('STOCK_IMPORT_WARN_LOOKALIKE',      'WARNING', NULL, 'Rows without a tag number and HUID that look like a piece already in stock (same category, purity and weights): {{n}}. Were they entered before?');

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
SELECT code, 'INVENTORY', 'SERVER', severity, CASE WHEN title IS NULL THEN 'INLINE' ELSE 'DIALOG' END FROM tmp_stock_import_server
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
SELECT code, 'en', title, message FROM tmp_stock_import_server
ON CONFLICT (message_code, lang_code) DO NOTHING;

-- 2. Captions and texts of the page
CREATE TEMP TABLE tmp_stock_import_texts (code VARCHAR(100) PRIMARY KEY, caption TEXT NOT NULL) ON COMMIT DROP;

INSERT INTO tmp_stock_import_texts (code, caption) VALUES
    ('IMPORT_TITLE',            'Import stock'),
    ('MENU_IMPORT_HINT',        'Bring in the shop''s pieces from a CSV file'),
    -- before the file
    ('IMPORT_TEMPLATE',         'Template'),
    ('IMPORT_CHOOSE',           'Choose file'),
    ('IMPORT_NO_FILE',          'No file chosen yet.'),
    ('IMPORT_HOW',              'Keep your list as an Excel workbook (.xlsx) with tag_no and huid set to Text, and save it as "CSV UTF-8" for the import. With the other CSV format Gujarati and Hindi become question marks.'),
    ('IMPORT_PRACTICE',         'First import into a separate practice client and compare the sums with your old books. Only then import into the real shop.'),
    ('IMPORT_BACKUP',           'Make a backup right before the import. An import can''t be undone.'),
    ('IMPORT_COLUMNS',          'Columns and your codes'),
    ('IMPORT_COLUMNS_REQUIRED', 'Must be filled: {{columns}}.'),
    ('IMPORT_COLUMNS_ALL',      'All columns: {{columns}}.'),
    ('IMPORT_COLUMNS_RULES',    'Numbers with a point and no comma (1234.5). Dates as day/month/year. stone_wt, net_wt and fine_wt are only compared with our own calculation. An empty tag_no gets a new number. making_type and making_value both empty: the category''s making charge.'),
    ('IMPORT_COLUMNS_STONES',   'Up to three kinds of stones per piece; the unit is CT or G. Several HUIDs of one piece go into one cell with a blank between them.'),
    ('IMPORT_LIMITS',           'At most {{rows}} rows and {{mb}} MB per file.'),
    ('IMPORT_CATEGORIES',       'Categories'),
    ('IMPORT_PURITIES',         'Purities'),
    ('IMPORT_STONE_TYPES',      'Stone types'),
    -- the check
    ('IMPORT_CHECK',            'Check'),
    ('IMPORT_CHECKING',         'Checking…'),
    ('IMPORT_CHECKED_GOOD',     '{{rows}} pieces, no problems. Compare the sums with your old books, then import. Nothing is stored yet.'),
    ('IMPORT_CHECKED_BAD',      '{{problems}} problems in {{rows}} rows. Correct the Excel workbook, never the CSV itself, save it as CSV UTF-8 again and choose it. Nothing is stored.'),
    ('IMPORT_CHECKED_FILE_BAD', 'This file can''t be imported. Nothing is stored.'),
    ('IMPORT_EMPTY_ROWS',       'Empty rows left out: {{n}}.'),
    ('IMPORT_SUMS',             'Sums per purity'),
    ('IMPORT_SUMS_PARTLY',      'Sums per purity, without the {{n}} rows that have a problem'),
    ('IMPORT_PURITY',           'Purity'),
    ('IMPORT_PIECES',           'Pieces'),
    ('IMPORT_DATES',            'Received between {{from}} and {{to}}.'),
    ('IMPORT_NEXT_NUMBERS',     'After the import, new tag numbers go on from: {{numbers}}.'),
    ('IMPORT_WARNINGS',         'Please look at this'),
    ('IMPORT_PROBLEMS',         'Problems'),
    ('IMPORT_PROBLEMS_FIRST',   'The first {{shown}} of {{all}} problems.'),
    ('IMPORT_DOWNLOAD',         'Download problems'),
    ('IMPORT_ROW',              'Row'),
    ('IMPORT_COLUMN',           'Column'),
    ('IMPORT_VALUE',            'In the file'),
    ('IMPORT_PROBLEM',          'Problem'),
    ('IMPORT_TOO_BIG',          'The file is larger than {{mb}} MB. Split it into several files.'),
    ('IMPORT_FILE_GONE',        'The file can''t be read. Is it still open in Excel, or was it moved? Choose it again.'),
    -- the import
    ('IMPORT_RUN',              'Import'),
    ('IMPORT_RUN_ASK',          'Import {{n}} pieces into {{branch}}? This can''t be undone.'),
    ('IMPORT_RUN_AGAIN',        'Import now'),
    ('IMPORT_RUNNING',          'Importing… Don''t close this page.'),
    ('IMPORT_DONE',             'Import {{no}}: {{n}} pieces are in stock.'),
    ('IMPORT_DONE_EARLIER',     'Import {{no}} was already stored by the first try: {{n}} pieces are in stock. Nothing was stored twice.'),
    ('IMPORT_NO_ANSWER',        'No answer from the server. Press the key again: nothing is imported twice.'),
    ('IMPORT_LEAVE_TITLE',      'Leave during the import?'),
    ('IMPORT_LEAVE',            'It is not sure yet whether the pieces are stored. If you leave, look under Past imports.'),
    -- past imports
    ('IMPORTS_TITLE',           'Past imports'),
    ('IMPORTS_EMPTY',           'Nothing was imported in this branch yet.'),
    ('IMPORT_NO',               'No.'),
    ('IMPORT_FILE',             'File'),
    ('IMPORT_AT',               'Imported'),
    ('IMPORT_BY',               'Imported by'),
    ('IMPORT_TITLE_NO',         'Import {{no}}'),
    ('IMPORT_STATUS_NOW',       'Status now'),
    ('IMPORT_STATUS_OTHER_BRANCH', 'In another branch'),
    ('IMPORT_PIECES_HINT',      'The weights are those of the import. Enter opens the piece.'),
    ('IMPORT_WRONG_FILE',       'Wrong file imported? A few pieces: correct them one by one. Mostly wrong and nothing else entered since: restore the backup. Already sold from it: remove the wrong pieces one by one; their numbers can''t be used again, so they need new labels.');

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
SELECT code, 'INVENTORY', 'CLIENT', 'INFO', 'INLINE' FROM tmp_stock_import_texts
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, message_text)
SELECT code, 'en', caption FROM tmp_stock_import_texts
ON CONFLICT (message_code, lang_code) DO NOTHING;

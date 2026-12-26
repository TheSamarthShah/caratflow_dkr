-- ============================================================================
-- Tag labels (D26): printing them, setting them up, and the reprints in a stock count's result.
-- ENGLISH ONLY: needs Hindi (hi) and Gujarati (gu). No plurals on purpose ("Labels: 1").
-- A second label is normal (labels tear, get wet, or show an old weight): these texts state facts and blame nobody.
-- Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING.
-- ============================================================================

-- 1. Errors.
INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES ('LABEL_PRINT_APPEND_ONLY', 'INVENTORY', 'SERVER', 'ERROR', 'DIALOG'),
       ('LABEL_NOT_IN_STOCK',      'INVENTORY', 'SERVER', 'ERROR', 'DIALOG'),
       ('LABEL_PRINTED_MEANWHILE', 'INVENTORY', 'SERVER', 'ERROR', 'DIALOG'),
       ('LABEL_TOO_MANY',          'INVENTORY', 'SERVER', 'ERROR', 'DIALOG'),
       ('LABEL_SIZE_INVALID',      'INVENTORY', 'SERVER', 'ERROR', 'INLINE'),
       ('LABEL_PART_OUTSIDE',      'INVENTORY', 'SERVER', 'ERROR', 'INLINE')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, message_text)
VALUES ('LABEL_PRINT_APPEND_ONLY', 'en', 'A printed label stays in the history. It can''t be changed or removed.'),
       ('LABEL_NOT_IN_STOCK',      'en', 'Nothing was printed. Not in stock any more: {{tags}}.'),
       ('LABEL_PRINTED_MEANWHILE', 'en', 'Nothing was printed. A label was printed in the meantime for: {{tags}}.'),
       ('LABEL_TOO_MANY',          'en', 'At most {{max}} labels can be printed at once.'),
       ('LABEL_SIZE_INVALID',      'en', 'Enter a number from {{min}} to {{max}} mm, with at most one decimal.'),
       ('LABEL_PART_OUTSIDE',      'en', 'This part goes over the edge of the label or over the other part.')
ON CONFLICT (message_code, lang_code) DO NOTHING;

-- 2. Captions.
CREATE TEMP TABLE tmp_label_texts (code VARCHAR(80) PRIMARY KEY, caption TEXT NOT NULL) ON COMMIT DROP;
INSERT INTO tmp_label_texts (code, caption)
VALUES
    ('UNIT_MM',                   'mm'),
    -- one piece (tag page)
    ('LABEL_PRINT',               'Print label'),
    ('LABEL_PRINT_OF',            'Print label {{tagNo}}'),
    ('LABEL_NO_PIECE',            'Save the piece first, then print its label.'),
    ('LABEL_SAVE_FIRST',          'Save first: a label shows what is stored, not what is being typed.'),
    ('LABEL_ONLY_IN_STOCK',       '{{tagNo}} is not in stock. Labels are only for pieces in stock.'),
    ('LABEL_ASK_AGAIN',           '{{tagNo}} has a label already. Labels printed: {{n}}, last {{at}} by {{by}}. Press {{key}} again to print one more.'),
    ('LABEL_NO_ANSWER',           'No label was printed. The server may have counted one all the same. Try again.'),
    ('LABEL_OUTDATED',            'Label out of date, print a new one: a weight, the purity or a HUID changed since the last label.'),
    ('LABEL_HISTORY',             'Labels printed: {{n}}'),
    ('LABEL_HISTORY_HINT',        'Counted when the print window opens, also if the print was then cancelled.'),
    ('LABEL_COPY',                'Label'),
    ('LABEL_AT',                  'Printed'),
    ('LABEL_BY',                  'By'),
    -- many pieces (stock list)
    ('LABEL_PRINT_MANY',          'Print labels'),
    ('LABELS_COUNTING',           'Counting the pieces in this list…'),
    ('LABELS_NOW',                'Labels to print: {{n}}'),
    ('LABELS_MAX',                'At most {{max}} at once. Left for the next print: {{n}}.'),
    ('LABELS_TOO_MANY',           'Too many with reprints: at most {{max}} at once. Filter the list first.'),
    ('LABELS_REPRINTS_OUT',       'Pieces that have a label already, not printed again: {{n}}'),
    ('LABELS_REPRINTS_IN',        'Of the pieces in this list, these get one more label: {{n}}'),
    ('LABELS_NOT_IN_STOCK',       'Left out, not in stock: {{n}}'),
    ('LABELS_PRINT',              'Print {{n}}'),
    ('LABEL_WITH_REPRINTS',       'Also reprint'),
    ('LABEL_ONLY_NEW',            'Only pieces without a label'),
    ('LABELS_OPENED',             'Print window opened. Labels: {{n}}.'),
    ('LABELS_LATER',              'Still without a label: {{n}}. Press {{key}} for the next ones.'),
    ('LABELS_RANGE',              'First {{first}}, last {{last}}. Labels missing, for example after a paper jam? Filter Tag no. "Between" the first missing number and {{last}}, then {{key}}, {{reprints}}, {{key}}.'),
    ('LABEL_CHECK_FAILED',        'The labels could not be counted. Try again.'),
    -- setting up
    ('LABEL_SETUP_TITLE',         'Tag labels'),
    ('MENU_LABEL_SETUP_HINT',     'Label size, shop name and printer, with a test label'),
    ('LABEL_SHOP_PART',           'The label, for all PCs of {{branch}}'),
    ('LABEL_PC_PART',             'The printer at this PC'),
    ('LABEL_PRESET',              'Label size'),
    ('LABEL_PRESET_100X15',       '100 × 15 mm (two parts of 30 mm)'),
    ('LABEL_PRESET_81X12',        '81 × 12 mm (two parts of 27.5 mm)'),
    ('LABEL_PRESET_66X10',        '66 × 10 mm (two parts of 20 mm)'),
    ('LABEL_PRESET_OWN',          'Own size'),
    ('LABEL_SHOP_NAME',           'Shop name on the label'),
    ('LABEL_SHOP_NAME_HINT',      'Short, at most 24 letters. Empty: the branch name.'),
    ('LABEL_GAP',                 'Gap between labels'),
    ('LABEL_GAP_HINT',            'Only a note for the printer driver, see below.'),
    ('LABEL_PART2_TURNED',        'Turn part 2 upside down'),
    ('LABEL_WIDTH',               'Label width'),
    ('LABEL_HEIGHT',              'Label height'),
    ('LABEL_PART1_X',             'Part 1 from left'),
    ('LABEL_PART1_Y',             'Part 1 from top'),
    ('LABEL_PART1_W',             'Part 1 width'),
    ('LABEL_PART1_H',             'Part 1 height'),
    ('LABEL_PART2_X',             'Part 2 from left'),
    ('LABEL_PART2_Y',             'Part 2 from top'),
    ('LABEL_PART2_W',             'Part 2 width'),
    ('LABEL_PART2_H',             'Part 2 height'),
    ('LABEL_DPI',                 'Printer resolution'),
    ('LABEL_DPI_HINT',            'On the printer''s type plate. Wrong here means a code that scans badly.'),
    ('LABEL_DPI_203',             '203 dpi (8 dots per mm)'),
    ('LABEL_DPI_300',             '300 dpi (12 dots per mm)'),
    ('LABEL_SHIFT_X',             'Move right'),
    ('LABEL_SHIFT_X_HINT',        'Minus moves left.'),
    ('LABEL_SHIFT_Y',             'Move down'),
    ('LABEL_SHIFT_Y_HINT',        'Minus moves up.'),
    ('LABEL_TEST',                'Test label'),
    ('LABEL_PREVIEW',             'Example'),
    ('LABEL_SAVED',               'Saved.'),
    ('LABEL_PC_NOT_KEPT',         'The label is saved for the shop, but this browser did not keep the printer settings.'),
    ('LABEL_SAVE_UNKNOWN',        'No answer from the server, so it is not certain that this was saved. Open this page again to see it.'),
    ('LABEL_LOAD_FAILED',         'The label settings could not be loaded. Open this page again.'),
    ('LABEL_DRIVER_TITLE',        'Set these once on this PC'),
    ('LABEL_DRIVER_SIZE',         'Printer driver: paper {{width}} × {{height}} mm, labels with gaps, gap {{gap}} mm, all margins 0.'),
    ('LABEL_DRIVER_SCALE',        'Printer driver: no scaling or "fit to page", direct thermal or ribbon as your roll needs, then let the printer measure the gap (calibrate).'),
    ('LABEL_DRIVER_CHROME',       'Chrome''s print window, More settings: this printer and its paper size, margins None, scale 100, headers and footers off. Chrome remembers it.'),
    ('LABEL_DRIVER_TEST',         'Print a test label and lay a ruler on it: 10 mm on the label must be 10 mm. If only the place is wrong, use Move right and Move down.'),
    ('LABEL_DRIVER_SCANNER',      'The code is a small QR code. It needs a 2D scanner; a laser scanner that reads only bars can''t read it. The test code says TEST.'),
    -- stock count result, change history
    ('COUNT_GROUP_RELABELLED',    'Found, label printed again'),
    ('COUNT_RELABELLED_HINT',     'Often a normal reason: a damaged label or a corrected weight. Look at the piece itself when in doubt. Only labels printed before the count ended.'),
    ('COUNT_LABELS',              'Labels printed: {{n}}, last {{at}} by {{by}}.'),
    ('AUDIT_TABLE_LABEL_SETTING', 'Tag label settings');

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
SELECT code, 'INVENTORY', 'CLIENT', 'INFO', 'INLINE' FROM tmp_label_texts
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, message_text)
SELECT code, 'en', caption FROM tmp_label_texts
ON CONFLICT (message_code, lang_code) DO NOTHING;

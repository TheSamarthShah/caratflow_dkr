-- ============================================================================
-- UI texts of the JSON screen templates (@cf/ui/templates: cf-screen-host, cf-master-screen,
-- cf-report-screen, confirm dialog, browser draft). Library texts, so no domain words here.
-- Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING. Placeholders use {{name}}.
-- ============================================================================

CREATE TEMP TABLE tmp_template_texts (code VARCHAR(100) PRIMARY KEY, caption TEXT NOT NULL) ON COMMIT DROP;

INSERT INTO tmp_template_texts (code, caption) VALUES
    ('CF_ACTION_NEW',         'New'),
    ('CF_ACTION_EDIT',        'Edit'),
    ('CF_ACTION_COPY',        'Copy'),
    ('CF_ACTION_SAVE',        'Save'),
    ('CF_ACTION_SAVE_NEW',    'Save & New'),
    ('CF_ACTION_CANCEL',      'Cancel'),
    ('CF_ACTION_RUN',         'Run'),
    ('CF_ACTION_NEXT_PART',   'Next part'),
    ('CF_ACTION_PREV_PART',   'Previous part'),
    ('CF_ACTION_GO_TO_LIST',  'Go to list'),
    ('CF_ACTION_GO_TO_FORM',  'Go to form'),
    ('CF_MODE_ADD',           'New'),
    ('CF_MODE_EDIT',          'Edit'),
    ('CF_MODE_COPY',          'Copy'),
    ('CF_MODE_DETAIL',        'View'),
    ('CF_LIST',               'List'),
    ('CF_RECORD',             'Details'),
    ('CF_FILTERS',            'Filters'),
    ('CF_RECORD_COUNT',       '{{count}} records'),
    ('CF_UNSAVED',            'Unsaved changes'),
    ('CF_LOADING',            'Loading…'),
    ('CF_LOAD_FAILED',        'Could not load the data. Try again.'),
    ('CF_SAVE_FAILED',        'Could not save. Your changes are still here; try again.'),
    ('CF_SCREEN_INVALID',     'This screen''s configuration has errors'),
    ('CF_REPORT_HINT',        'Set the filters and press {{key}} to run the report.'),
    ('CF_DRAFT_FOUND',        'Unsaved changes found'),
    ('CF_DRAFT_SAVED_AT',     'from {{time}}'),
    ('CF_DRAFT_RESTORE',      'Restore'),
    ('CF_DRAFT_DISCARD',      'Discard'),
    ('CF_DISCARD_TITLE',      'Discard unsaved changes?'),
    ('CF_DISCARD_MESSAGE',    'The changes you made on this screen will be lost.'),
    ('CF_DISCARD_CONFIRM',    'Discard'),
    ('CF_DISCARD_CANCEL',     'Keep editing');

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
SELECT code, 'COMMON', 'CLIENT', 'INFO', 'INLINE'
FROM tmp_template_texts
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
SELECT code, 'en', NULL, caption FROM tmp_template_texts
ON CONFLICT (message_code, lang_code) DO NOTHING;

DROP TABLE IF EXISTS tmp_template_texts;

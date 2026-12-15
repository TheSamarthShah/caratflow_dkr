CREATE TEMP TABLE tmp_grid_texts (code VARCHAR(100) PRIMARY KEY, caption TEXT NOT NULL) ON COMMIT DROP;

INSERT INTO tmp_grid_texts (code, caption) VALUES
    ('CF_GRID_OPERATOR', 'Condition'),
    ('CF_GRID_contains', 'Contains'),
    ('CF_GRID_startsWith', 'Starts with'),
    ('CF_GRID_endsWith', 'Ends with'),
    ('CF_GRID_eq', 'Equals'),
    ('CF_GRID_ne', 'Does not equal'),
    ('CF_GRID_gt', 'Greater than'),
    ('CF_GRID_lt', 'Less than'),
    ('CF_GRID_between', 'Between'),
    ('CF_GRID_empty', 'Is empty'),
    ('CF_GRID_in', 'Is one of'),
    ('CF_GRID_TO', 'To'),
    ('CF_GRID_ANY', 'Match any filter'),
    ('CF_GRID_APPLY', 'Apply'),
    ('CF_GRID_CLEAR', 'Clear'),
    ('CF_GRID_LOADING', 'Loading'),
    ('CF_GRID_NO', '#'),
    ('CF_GRID_SELECT', 'Select'),
    ('CF_GRID_FILTER', 'Filter'),
    ('CF_GRID_ACTIONS', 'Actions'),
    ('CF_GRID_DATE', 'dd/MM/yyyy'),
    ('DEV_GRID_CLIENT', 'Client · 500 tags'),
    ('DEV_GRID_SERVER', 'Server · 20,000 tags'),
    ('DEV_GRID_TAGS', 'Tag inventory'),
    ('TAG_ITEM', 'Item'),
    ('view', 'View');

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
SELECT code, 'COMMON', 'CLIENT', 'INFO', 'INLINE' FROM tmp_grid_texts
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
SELECT code, 'en', NULL, caption FROM tmp_grid_texts
ON CONFLICT (message_code, lang_code) DO NOTHING;

DROP TABLE IF EXISTS tmp_grid_texts;

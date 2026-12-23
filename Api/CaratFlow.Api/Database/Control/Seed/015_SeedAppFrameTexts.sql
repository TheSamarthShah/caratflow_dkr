-- ============================================================================
-- App frame texts: top bar menu, home page, the sign-in form and the "page doesn't exist" screen.
-- Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING. Placeholders use {{name}}.
-- ============================================================================

CREATE TEMP TABLE tmp_frame_texts (code VARCHAR(100) PRIMARY KEY, caption TEXT NOT NULL) ON COMMIT DROP;

INSERT INTO tmp_frame_texts (code, caption) VALUES
    ('MENU_OPEN',              'Menu'),
    ('MENU_HOME',              'Home'),
    ('MENU_SIGN_OUT',          'Sign out'),
    ('MENU_GROUP_MASTERS',     'Masters'),
    ('MENU_GROUP_REPORTS',     'Reports'),
    ('MENU_GROUP_DEV',         'Developer'),
    ('MENU_GROUP_SETUP',       'Setup'),
    ('MENU_SEARCH',            'Search screens'),
    ('MENU_NO_MATCH',          'No screen found.'),
    ('MENU_NO_MATCH_SCAN',     'No screen found. A scanned tag was not added to the bill.'),
    ('MENU_PARTY_HINT',        'Customers, suppliers, karigars, hallmark centres'),
    ('MENU_RATE_HINT',         'Today''s buy and sell rates per purity'),
    ('MENU_RATE_HISTORY_HINT', 'Past rates of one purity, with averages'),
    ('MENU_DEV_FORM',          'Form playground'),
    ('MENU_DEV_FORM_HINT',     'Sale document layout with fake data'),
    ('MENU_DEV_GRID',          'Grid playground'),
    ('MENU_DEV_GRID_HINT',     'Grid editing, paging and totals'),
    ('MENU_DEV_TAG',           'Tag playground'),
    ('MENU_DEV_TAG_HINT',      'Tag entry experiments'),
    ('HOME_WELCOME',           'Welcome, {{name}}'),
    ('HOME_SUBTITLE',          'Branch: {{branch}}. Pick a screen to open.'),
    ('HOME_KEYS',              'Alt+M opens the menu from any screen, Alt+H comes back here.'),
    ('HOME_TYPE_TO_SEARCH',    'Type to find a screen.'),
    ('SIGNIN_TITLE',           'Sign in'),
    ('SIGNIN_CLIENT',          'Client code'),
    ('SIGNIN_LOGIN',           'Login'),
    ('SIGNIN_PASSWORD',        'Password'),
    ('SIGNIN_SUBMIT',          'Sign in'),
    ('PAGE_NOT_FOUND_TITLE',   'This page doesn''t exist'),
    ('PAGE_NOT_FOUND_TEXT',    'There is no screen at {{path}}. Check the address, or start again from home.'),
    ('PAGE_NOT_FOUND_HOME',    'Go to home');

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
SELECT code, 'COMMON', 'CLIENT', 'INFO', 'INLINE'
FROM tmp_frame_texts
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
SELECT code, 'en', NULL, caption FROM tmp_frame_texts
ON CONFLICT (message_code, lang_code) DO NOTHING;

DROP TABLE IF EXISTS tmp_frame_texts;

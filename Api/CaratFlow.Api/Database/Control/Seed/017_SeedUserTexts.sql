-- ============================================================================
-- Staff users, passwords and master commands (D14). Idempotent (DbUp RunAlways):
-- ON CONFLICT DO NOTHING. Placeholders use {{name}}.
-- ============================================================================

-- Server messages ------------------------------------------------------------
INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES
    -- INLINE: the sign-in form catches it and switches to "set a new password".
    ('PASSWORD_CHANGE_REQUIRED', 'AUTH',  'SERVER', 'WARNING', 'INLINE'),
    ('PASSWORD_CURRENT_WRONG',   'AUTH',  'SERVER', 'ERROR',   'INLINE'),
    ('PASSWORD_TOO_SHORT',       'AUTH',  'BOTH',   'ERROR',   'INLINE'),
    ('PASSWORD_TOO_LONG',        'AUTH',  'SERVER', 'ERROR',   'INLINE'),
    ('PASSWORD_SAME_AS_CURRENT', 'AUTH',  'SERVER', 'ERROR',   'INLINE'),
    ('PASSWORD_RESET_SELF',      'USERS', 'SERVER', 'ERROR',   'TOAST'),
    ('USER_NOT_FOUND',           'USERS', 'SERVER', 'ERROR',   'TOAST'),
    ('USER_LOGIN_EXISTS',        'USERS', 'SERVER', 'ERROR',   'INLINE'),
    ('USER_LOGIN_INVALID',       'USERS', 'SERVER', 'ERROR',   'INLINE'),
    ('USER_ROLE_INVALID',        'USERS', 'SERVER', 'ERROR',   'INLINE'),
    ('USER_LAST_OWNER',          'USERS', 'SERVER', 'ERROR',   'DIALOG'),
    ('USER_OWN_ROLE',            'USERS', 'SERVER', 'ERROR',   'INLINE'),
    ('USER_SELF_DEACTIVATE',     'USERS', 'SERVER', 'ERROR',   'INLINE'),
    ('USER_OWNER_ONLY',          'USERS', 'SERVER', 'ERROR',   'TOAST'),
    ('USER_LOGIN_NOT_CREATED',   'USERS', 'SERVER', 'ERROR',   'DIALOG'),
    ('VALIDATION_ERROR',         'COMMON','SERVER', 'ERROR',   'INLINE')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
VALUES
    ('PASSWORD_CHANGE_REQUIRED', 'en', NULL, 'Your password was reset. Choose a new password to continue.'),
    ('PASSWORD_CURRENT_WRONG',   'en', NULL, 'The current password is incorrect.'),
    ('PASSWORD_TOO_SHORT',       'en', NULL, 'Use at least {{min}} characters.'),
    ('PASSWORD_TOO_LONG',        'en', NULL, 'Use at most {{max}} characters.'),
    ('PASSWORD_SAME_AS_CURRENT', 'en', NULL, 'Choose a password different from the current one.'),
    ('PASSWORD_RESET_SELF',      'en', NULL, 'To change your own password, use Change password.'),
    ('USER_NOT_FOUND',           'en', NULL, 'This user does not exist.'),
    ('USER_LOGIN_EXISTS',        'en', NULL, 'This login name is already used.'),
    ('USER_LOGIN_INVALID',       'en', NULL, 'Use 3 to 60 lower-case letters, digits, dot, dash or underscore, starting with a letter or digit.'),
    ('USER_ROLE_INVALID',        'en', NULL, 'Choose a role from the list.'),
    ('USER_LAST_OWNER',          'en', 'Last owner', 'This is the last active owner. Make another user owner first.'),
    ('USER_OWN_ROLE',            'en', NULL, 'You cannot change your own role.'),
    ('USER_SELF_DEACTIVATE',     'en', NULL, 'You cannot deactivate yourself.'),
    ('USER_OWNER_ONLY',          'en', NULL, 'Only an owner can create or change an owner.'),
    ('USER_LOGIN_NOT_CREATED',   'en', 'Login not created', 'The user was saved, but the sign-in could not be created. Save the user again to retry.'),
    ('VALIDATION_ERROR',         'en', NULL, 'This value is not valid.')
ON CONFLICT (message_code, lang_code) DO NOTHING;

-- UI texts ----------------------------------------------------------------------
CREATE TEMP TABLE tmp_user_texts (code VARCHAR(100) PRIMARY KEY, caption TEXT NOT NULL) ON COMMIT DROP;

INSERT INTO tmp_user_texts (code, caption) VALUES
    ('USER_TITLE',               'Users'),
    ('MENU_USER_HINT',           'Staff sign-ins, roles and branches'),
    ('USER_ID',                  'Login name'),
    ('USER_ID_HINT',             'Lower-case letters, digits, dot, dash or underscore. Cannot be changed later.'),
    ('USER_FULL_NAME',           'Full name'),
    ('USER_ROLE',                'Role'),
    ('USER_ROLE_HINT',           'Decides what this user may do.'),
    ('USER_BRANCH',              'Home branch'),
    ('USER_BRANCH_HINT',         'Selected at sign-in unless another branch is chosen.'),
    ('USER_IS_ACTIVE',           'Active'),
    ('USER_IS_ACTIVE_HINT',      'An inactive user cannot sign in; open sessions end.'),
    ('USER_HAS_LOGIN',           'Has sign-in'),
    ('USER_MUST_CHANGE',         'Must change password'),
    ('USER_LAST_LOGIN',          'Last sign-in'),
    ('USER_SECTION_MAIN',        'User'),
    ('USER_SECTION_LOGIN',       'Sign-in'),
    ('ROLE_OWNER',               'Owner'),
    ('ROLE_ADMIN',               'Admin'),
    ('ROLE_MANAGER',             'Manager'),
    ('ROLE_CASHIER',             'Cashier'),
    ('ROLE_AUDITOR',             'Auditor'),
    ('USER_RESET_PASSWORD',      'Reset password'),
    ('USER_RESET_CONFIRM_TITLE', 'Reset password?'),
    ('USER_RESET_CONFIRM_TEXT',  '{{name}} gets a temporary password and is signed out everywhere.'),
    ('USER_TEMP_PASSWORD_TITLE', 'Temporary password'),
    ('USER_CREATED_PASSWORD_TITLE', 'User added: first password'),
    ('USER_TEMP_PASSWORD_SHOW',  'Show'),
    ('USER_TEMP_PASSWORD_HIDE',  'Hide'),
    ('USER_TEMP_PASSWORD_TEXT',  'Give this password to {{name}} (login {{login}}). It is shown only once and must be changed at the next sign-in.'),
    ('USER_TEMP_PASSWORD_COPY',  'Copy'),
    ('USER_TEMP_PASSWORD_COPIED','Copied'),
    ('USER_TEMP_PASSWORD_DONE',  'Done'),
    ('CF_COMMAND_FAILED',        'The command failed. Try again.'),
    ('BRANCH_ID',                'Id'),
    ('BRANCH_CODE',              'Code'),
    ('BRANCH_NAME',              'Branch'),
    ('BRANCH_CITY',              'City'),
    ('SIGNIN_MUST_CHANGE',       'Your password was reset. Choose a new password to continue.'),
    ('SIGNIN_SET_PASSWORD',      'Set password and sign in'),
    ('PASSWORD_NEW',             'New password'),
    ('PASSWORD_REPEAT',          'Repeat new password'),
    ('PASSWORD_RULE',            'At least 8 characters. A short sentence is easy to remember.'),
    ('PASSWORD_MISMATCH',        'The two passwords are not the same.'),
    ('PASSWORD_CHANGE_TITLE',    'Change password'),
    ('PASSWORD_CHANGE_INTRO',    'Your other devices are signed out; this one stays signed in.'),
    ('PASSWORD_CURRENT',         'Current password'),
    ('PASSWORD_CHANGE_SUBMIT',   'Change password'),
    ('PASSWORD_CHANGED',         'Password changed.'),
    ('MENU_CHANGE_PASSWORD',     'Password');

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
SELECT code, 'USERS', 'CLIENT', 'INFO', 'INLINE'
FROM tmp_user_texts
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
SELECT code, 'en', NULL, caption FROM tmp_user_texts
ON CONFLICT (message_code, lang_code) DO NOTHING;

DROP TABLE IF EXISTS tmp_user_texts;

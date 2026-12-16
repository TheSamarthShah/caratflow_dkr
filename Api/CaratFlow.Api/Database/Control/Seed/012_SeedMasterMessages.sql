-- ============================================================================
-- Server messages of the lookup endpoint and the master slices (parties, daily rates).
-- Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING. Placeholders use {{name}}.
-- ============================================================================

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES
    ('LOOKUP_NOT_REGISTERED', 'COMMON', 'SERVER', 'ERROR', 'TOAST'),
    ('LOOKUP_PARAM_REQUIRED', 'COMMON', 'SERVER', 'ERROR', 'INLINE'),
    ('FIELD_TOO_LONG',        'COMMON', 'SERVER', 'ERROR', 'INLINE'),
    ('VALUE_NEGATIVE',        'COMMON', 'SERVER', 'ERROR', 'INLINE'),
    ('TOO_MANY_DECIMALS',     'COMMON', 'SERVER', 'ERROR', 'INLINE'),
    ('VALUE_TOO_LARGE',       'COMMON', 'SERVER', 'ERROR', 'INLINE'),
    ('CODE_INVALID',          'COMMON', 'SERVER', 'ERROR', 'INLINE'),
    ('PHONE_INVALID',         'COMMON', 'SERVER', 'ERROR', 'INLINE'),
    ('EMAIL_INVALID',         'COMMON', 'SERVER', 'ERROR', 'INLINE'),
    ('GSTIN_INVALID',         'CORE',   'BOTH',   'ERROR', 'INLINE'),
    ('GSTIN_STATE_MISMATCH',  'CORE',   'SERVER', 'ERROR', 'INLINE'),
    ('STATE_CODE_INVALID',    'CORE',   'SERVER', 'ERROR', 'INLINE'),
    ('MASTER_DELETE_NOT_ALLOWED', 'COMMON', 'SERVER', 'ERROR', 'DIALOG'),
    ('PARTY_NOT_FOUND',       'CORE',   'SERVER', 'ERROR', 'TOAST'),
    ('PARTY_CODE_EXISTS',     'CORE',   'SERVER', 'ERROR', 'INLINE'),
    ('PARTY_ROLE_REQUIRED',   'CORE',   'SERVER', 'ERROR', 'INLINE')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
VALUES
    ('LOOKUP_NOT_REGISTERED', 'en', NULL, 'This search is not available. Please contact support.'),
    ('LOOKUP_PARAM_REQUIRED', 'en', NULL, 'Fill in the field this search depends on first.'),
    ('FIELD_TOO_LONG',        'en', NULL, 'At most {{max}} characters.'),
    ('VALUE_NEGATIVE',        'en', NULL, 'Cannot be negative.'),
    ('TOO_MANY_DECIMALS',     'en', NULL, 'At most {{scale}} decimals.'),
    ('VALUE_TOO_LARGE',       'en', NULL, 'This number is too large.'),
    ('CODE_INVALID',          'en', NULL, 'Use letters, digits, / - or _ only.'),
    ('PHONE_INVALID',         'en', NULL, 'Enter a phone number of 6 to 15 digits.'),
    ('EMAIL_INVALID',         'en', NULL, 'Enter a valid email address.'),
    ('GSTIN_INVALID',         'en', NULL, 'Enter a valid 15-character GSTIN (e.g. 24ABCDE1234F1Z5).'),
    ('GSTIN_STATE_MISMATCH',  'en', NULL, 'The GSTIN belongs to state {{state}}. Correct the state code or the GSTIN.'),
    ('STATE_CODE_INVALID',    'en', NULL, 'Enter the 2-digit GST state code (e.g. 24).'),
    ('MASTER_DELETE_NOT_ALLOWED', 'en', 'Cannot delete', 'Masters are not deleted. Untick "Active" to stop using it.'),
    ('PARTY_NOT_FOUND',       'en', NULL, 'This party does not exist or belongs to another branch.'),
    ('PARTY_CODE_EXISTS',     'en', NULL, 'Party code {{code}} is already used.'),
    ('PARTY_ROLE_REQUIRED',   'en', NULL, 'Tick at least one: customer, supplier, labour or hallmark centre.')
ON CONFLICT (message_code, lang_code) DO NOTHING;

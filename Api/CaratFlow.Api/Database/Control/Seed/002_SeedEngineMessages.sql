-- ============================================================================
-- Messages used by the shared form/grid engine and BaseRepository concurrency
-- (Idempotent - safe for DbUp RunAlways). Placeholders use {{name}}.
-- ============================================================================

INSERT INTO core.languages (code, name, native_name, is_default, is_active)
VALUES ('en', 'English', 'English', TRUE, TRUE)
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
VALUES
    ('FIELD_REQUIRED',           'COMMON', 'BOTH',   'ERROR',   'INLINE'),
    ('FIELD_MAX_LENGTH',         'COMMON', 'CLIENT', 'ERROR',   'INLINE'),
    ('FIELD_MIN_VALUE',          'COMMON', 'CLIENT', 'ERROR',   'INLINE'),
    ('FIELD_MAX_VALUE',          'COMMON', 'CLIENT', 'ERROR',   'INLINE'),
    ('FIELD_INVALID_NUMBER',     'COMMON', 'CLIENT', 'ERROR',   'INLINE'),
    ('FIELD_SCALE_EXCEEDED',     'COMMON', 'CLIENT', 'ERROR',   'INLINE'),
    ('FIELD_PRECISION_EXCEEDED', 'COMMON', 'CLIENT', 'ERROR',   'INLINE'),
    ('FIELD_INVALID_DATE',       'COMMON', 'CLIENT', 'ERROR',   'INLINE'),
    ('FIELD_INVALID_DATETIME',   'COMMON', 'CLIENT', 'ERROR',   'INLINE'),
    ('FIELD_INVALID_TIME',       'COMMON', 'CLIENT', 'ERROR',   'INLINE'),
    ('FIELD_INVALID_OPTION',     'COMMON', 'CLIENT', 'ERROR',   'INLINE'),
    ('CONCURRENCY_CONFLICT',     'COMMON', 'SERVER', 'WARNING', 'DIALOG')
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
VALUES
    ('FIELD_REQUIRED',           'en', NULL, 'This field is required.'),
    ('FIELD_MAX_LENGTH',         'en', NULL, 'Maximum {{max}} characters allowed.'),
    ('FIELD_MIN_VALUE',          'en', NULL, 'Value must be at least {{min}}.'),
    ('FIELD_MAX_VALUE',          'en', NULL, 'Value must not exceed {{max}}.'),
    ('FIELD_INVALID_NUMBER',     'en', NULL, 'Enter a valid number.'),
    ('FIELD_SCALE_EXCEEDED',     'en', NULL, 'Maximum {{scale}} decimal places allowed.'),
    ('FIELD_PRECISION_EXCEEDED', 'en', NULL, 'Maximum {{digits}} digits allowed before the decimal point.'),
    ('FIELD_INVALID_DATE',       'en', NULL, 'Enter a valid date (DD/MM/YYYY).'),
    ('FIELD_INVALID_DATETIME',   'en', NULL, 'Enter a valid date and time.'),
    ('FIELD_INVALID_TIME',       'en', NULL, 'Enter a valid time (HH:mm).'),
    ('FIELD_INVALID_OPTION',     'en', NULL, 'Select a value from the list.'),
    ('CONCURRENCY_CONFLICT',     'en', 'Record changed',
        'Another user changed or deleted this record after you opened it. Your changes were not saved. Reload to see the latest data, then apply your changes again.')
ON CONFLICT (message_code, lang_code) DO NOTHING;

-- ============================================================================
-- UI texts of the party master (/s/party) and the GST state names (party state code, later billing).
-- Idempotent (DbUp RunAlways): ON CONFLICT DO NOTHING.
-- ============================================================================

CREATE TEMP TABLE tmp_party_texts (code VARCHAR(100) PRIMARY KEY, caption TEXT NOT NULL) ON COMMIT DROP;

INSERT INTO tmp_party_texts (code, caption) VALUES
    ('PARTY_TITLE',          'Parties'),
    ('PARTY_ID',             'ID'),
    ('PARTY_CODE',           'Code'),
    ('PARTY_CODE_HINT',      'Can''t be changed after saving'),
    ('PARTY_NAME',           'Name'),
    ('PARTY_TRADE_NAME',     'Trade name'),
    ('PARTY_PHONE',          'Phone'),
    ('PARTY_ALT_PHONE',      'Other phone'),
    ('PARTY_EMAIL',          'Email'),
    ('PARTY_ADDRESS',        'Address'),
    ('PARTY_CITY',           'City'),
    ('PARTY_STATE_CODE',     'State'),
    ('PARTY_STATE_HINT',     'Filled from the GSTIN when left blank'),
    ('PARTY_IS_CUSTOMER',    'Customer'),
    ('PARTY_IS_SUPPLIER',    'Supplier'),
    ('PARTY_IS_LABOUR',      'Karigar / labour'),
    ('PARTY_IS_HALLMARK',    'Hallmark centre'),
    ('PARTY_GSTIN',          'GSTIN'),
    ('PARTY_GSTIN_HINT',     '15 characters, e.g. 24ABCDE1234F1Z5'),
    ('PARTY_PAN',            'PAN'),
    ('PARTY_PAN_HINT',       'Type only to add or replace; the stored PAN is never shown'),
    ('PARTY_PAN_ON_FILE',    'PAN on file'),
    ('PAN_MASK_PREFIX',      'XXXXXX'),
    ('PARTY_CREDIT_LIMIT',   'Credit limit'),
    ('PARTY_METAL_LIMIT',    'Metal limit'),
    ('PARTY_IS_ACTIVE',      'Active'),
    ('PARTY_SECTION_MAIN',   'Party'),
    ('PARTY_SECTION_ROLES',  'Roles'),
    ('PARTY_SECTION_TAX',    'GST and PAN'),
    ('PARTY_SECTION_LIMITS', 'Limits'),
    ('ROW_VERSION',          'Version'),
    ('GST_STATE_01', '01 · Jammu and Kashmir'),
    ('GST_STATE_02', '02 · Himachal Pradesh'),
    ('GST_STATE_03', '03 · Punjab'),
    ('GST_STATE_04', '04 · Chandigarh'),
    ('GST_STATE_05', '05 · Uttarakhand'),
    ('GST_STATE_06', '06 · Haryana'),
    ('GST_STATE_07', '07 · Delhi'),
    ('GST_STATE_08', '08 · Rajasthan'),
    ('GST_STATE_09', '09 · Uttar Pradesh'),
    ('GST_STATE_10', '10 · Bihar'),
    ('GST_STATE_11', '11 · Sikkim'),
    ('GST_STATE_12', '12 · Arunachal Pradesh'),
    ('GST_STATE_13', '13 · Nagaland'),
    ('GST_STATE_14', '14 · Manipur'),
    ('GST_STATE_15', '15 · Mizoram'),
    ('GST_STATE_16', '16 · Tripura'),
    ('GST_STATE_17', '17 · Meghalaya'),
    ('GST_STATE_18', '18 · Assam'),
    ('GST_STATE_19', '19 · West Bengal'),
    ('GST_STATE_20', '20 · Jharkhand'),
    ('GST_STATE_21', '21 · Odisha'),
    ('GST_STATE_22', '22 · Chhattisgarh'),
    ('GST_STATE_23', '23 · Madhya Pradesh'),
    ('GST_STATE_24', '24 · Gujarat'),
    ('GST_STATE_26', '26 · Dadra and Nagar Haveli and Daman and Diu'),
    ('GST_STATE_27', '27 · Maharashtra'),
    ('GST_STATE_29', '29 · Karnataka'),
    ('GST_STATE_30', '30 · Goa'),
    ('GST_STATE_31', '31 · Lakshadweep'),
    ('GST_STATE_32', '32 · Kerala'),
    ('GST_STATE_33', '33 · Tamil Nadu'),
    ('GST_STATE_34', '34 · Puducherry'),
    ('GST_STATE_35', '35 · Andaman and Nicobar Islands'),
    ('GST_STATE_36', '36 · Telangana'),
    ('GST_STATE_37', '37 · Andhra Pradesh'),
    ('GST_STATE_38', '38 · Ladakh'),
    ('GST_STATE_97', '97 · Other territory');

INSERT INTO core.app_messages (code, module, scope, severity, display_type)
SELECT code, 'CORE', 'CLIENT', 'INFO', 'INLINE'
FROM tmp_party_texts
ON CONFLICT (code) DO NOTHING;

INSERT INTO core.app_message_translations (message_code, lang_code, title, message_text)
SELECT code, 'en', NULL, caption FROM tmp_party_texts
ON CONFLICT (message_code, lang_code) DO NOTHING;

DROP TABLE IF EXISTS tmp_party_texts;

-- ============================================================================
-- CORE SEED DATA (Idempotent - Safe for DbUp RunAlways)
-- ============================================================================

-- 1. Default Branch (Update details from the app settings UI later)
INSERT INTO core.branches (code, name, state_code, is_default, is_active)
VALUES ('MAIN', 'Main Showroom', '24', TRUE, TRUE)
ON CONFLICT (code) DO NOTHING;

-- Its invoice prefix (112, D18). Only where none is set, so a shop's own prefix stays; not when another branch has it (unique).
UPDATE core.branches SET invoice_prefix = 'MAIN'
WHERE code = 'MAIN' AND invoice_prefix IS NULL
  AND NOT EXISTS (SELECT 1 FROM core.branches WHERE invoice_prefix = 'MAIN');

-- 2. Metal Purities (Standard Indian jewelry purities & 999 fine references)
INSERT INTO core.metal_purities (code, name, metal_type, touch_percent, is_fine_reference, is_active)
VALUES
    ('AU999', '24K Fine Gold (999)',    'GOLD',     99.900, TRUE,  TRUE),
    ('AU995', '24K Gold Bar (995)',     'GOLD',     99.500, FALSE, TRUE),
    ('AU916', '22K Gold (916)',         'GOLD',     91.600, FALSE, TRUE),
    ('AU750', '18K Gold (750)',         'GOLD',     75.000, FALSE, TRUE),
    ('AU585', '14K Gold (585)',         'GOLD',     58.500, FALSE, TRUE),
    ('AG999', 'Fine Silver (999)',      'SILVER',   99.900, TRUE,  TRUE),
    ('AG925', 'Sterling Silver (925)',  'SILVER',   92.500, FALSE, TRUE),
    ('PT950', 'Platinum (950)',         'PLATINUM', 95.000, TRUE,  TRUE)
ON CONFLICT (code) DO NOTHING;

-- 3. Measurement Units
INSERT INTO core.units (code, name, conversion_to_grams, is_active)
VALUES
    ('GM',  'Gram',      1.000000, TRUE),
    ('CT',  'Carat',     0.200000, TRUE),
    ('MG',  'Milligram', 0.001000, TRUE),
    ('PCS', 'Pieces',    NULL,     TRUE)
ON CONFLICT (code) DO NOTHING;

-- 4. GST Tax Rules (Standard India HSN/SAC slabs for jewelry & job work)
INSERT INTO core.tax_rules (code, name, hsn_sac_code, cgst_percent, sgst_percent, igst_percent, is_active)
VALUES
    ('GST_3_JEWELLERY', 'GST 3% - Gold/Silver Jewellery', '7113', 1.50, 1.50,  3.00, TRUE),
    ('GST_3_BULLION',   'GST 3% - Bullion / Coins',       '7108', 1.50, 1.50,  3.00, TRUE),
    ('GST_5_LABOUR',    'GST 5% - Job Work / Labour',     '9988', 2.50, 2.50,  5.00, TRUE),
    ('GST_18_SERVICE',  'GST 18% - Repairs / Services',   '9987', 9.00, 9.00, 18.00, TRUE),
    ('GST_0_EXEMPT',    'GST 0% - Exempt / Non-GST',      '0000', 0.00, 0.00,  0.00, TRUE)
ON CONFLICT (code) DO NOTHING;

-- 5. Default System Settings & Module Flags
INSERT INTO core.system_settings (key, value, description)
VALUES
    ('enabled_modules', '["core","inventory","sales","purchase","labour","orders","ledger","ai"]'::jsonb, 'Active modules for this deployment'),
    ('kyc_pan_threshold_inr', '200000'::jsonb, 'Transaction value in INR requiring customer PAN'),
    ('estimate_valid_days', '0'::jsonb, 'Days an estimate''s price is good for (0 = that day only, at most 30)'),
    ('cash_difference_limit', '100'::jsonb, 'Largest cash difference (₹) a day may close with, without a reason (D21)'),
    ('old_gold_difference_limit', '500'::jsonb, 'Largest difference (₹) between a bill''s old gold and its second weighing without a reason (D22)')
ON CONFLICT (key) DO NOTHING;
-- ============================================================================
-- DEVELOPMENT ONLY: made-up demo data for local testing. Run by DevClientSeeder (DevClient:DemoData = true)
-- after the client migrations, in ONE transaction with app.current_user_id = 'admin', so the audit columns and
-- the change history show who wrote it.
--
-- NOT a DbUp seed: its resource name (CaratFlow.Api.Database.Dev.*) matches neither ".Database.Scripts." nor
-- ".Database.Seed.", so production client databases never see it.
--
-- Safe to run on every start:
--   * branches, users, parties: ON CONFLICT DO NOTHING (a row you changed in the app is never overwritten)
--   * rates (add-only table): only for a purity that has no rate at all
--   * tags: only while inventory.tag is empty (tag numbers come from the live series, like TagService)
-- No PANs: those only go through IPanProtector (D7).
-- ============================================================================

-- 1. A second branch in another state (Maharashtra, 27): branch isolation and another invoice series.
--    Same fake PAN as the dev MAIN branch (one legal entity, one GSTIN per state).
INSERT INTO core.branches (code, name, legal_name, state_code, invoice_prefix, gstin, phone, address, city, pincode, bis_license_no)
VALUES ('MUM', 'Mumbai Showroom', 'Development Jewellers Pvt Ltd', '27', 'MUM', '27AAAAA0000A1Z5',
        '02222000001', '12 Zaveri Bazaar, Kalbadevi', 'Mumbai', '400002', 'HM/C-0000000002')
ON CONFLICT DO NOTHING;

-- 2. One user per role (logins with the dev admin password are added by DevDemoData.cs).
INSERT INTO core.users (id, branch_id, username, full_name, role)
SELECT u.id, b.id, u.id, u.full_name, u.role
FROM (VALUES
        ('admin2',  'MAIN', 'Demo Admin',          'ADMIN'),
        ('manager', 'MAIN', 'Demo Manager',        'MANAGER'),
        ('cashier', 'MAIN', 'Demo Cashier',        'CASHIER'),
        ('auditor', 'MAIN', 'Demo Auditor',        'AUDITOR'),
        ('mumbai',  'MUM',  'Demo Mumbai Cashier', 'CASHIER')
     ) AS u (id, branch_code, full_name, role)
JOIN core.branches b ON b.code = u.branch_code
ON CONFLICT DO NOTHING;

-- 3. Parties, shared by all branches (branch_id NULL). Phones 90000000NN are easy to type at the counter.
INSERT INTO core.parties (party_code, name, trade_name, phone, alt_phone, email, address, city, state_code,
                          is_customer, is_supplier, is_labour, is_hallmark_center, gstin, credit_limit_inr, metal_limit_grams)
VALUES
    -- Retail customers in Gujarat (same state as MAIN: CGST + SGST)
    ('CUST-001', 'Ramesh Patel',          NULL, '9000000001', NULL,         NULL,                'B-14 Shanti Nagar, Navrangpura', 'Ahmedabad',   '24', TRUE,  FALSE, FALSE, FALSE, NULL, 0, 0),
    ('CUST-002', 'Priya Shah',            NULL, '9000000002', NULL,         'priya@example.com', '7 Satellite Road',               'Ahmedabad',   '24', TRUE,  FALSE, FALSE, FALSE, NULL, 0, 0),
    ('CUST-003', 'Anjali Desai',          NULL, '9000000003', NULL,         NULL,                '22 Alkapuri',                    'Vadodara',    '24', TRUE,  FALSE, FALSE, FALSE, NULL, 0, 0),
    ('CUST-004', 'Mohammed Iqbal Shaikh', NULL, '9000000004', NULL,         NULL,                'Zampa Bazaar',                   'Surat',       '24', TRUE,  FALSE, FALSE, FALSE, NULL, 0, 0),
    ('CUST-005', 'Kavita Mehta',          NULL, '9000000005', '9000000105', NULL,                '3 Kalawad Road',                 'Rajkot',      '24', TRUE,  FALSE, FALSE, FALSE, NULL, 0, 0),
    ('CUST-006', 'Suresh Kumar Yadav',    NULL, '9000000006', NULL,         NULL,                'Sector 21',                      'Gandhinagar', '24', TRUE,  FALSE, FALSE, FALSE, NULL, 0, 0),
    ('CUST-007', 'Neha Joshi',            NULL, '9000000007', NULL,         NULL,                NULL,                             'Ahmedabad',   '24', TRUE,  FALSE, FALSE, FALSE, NULL, 0, 0),
    ('CUST-012', 'Fatima Bano',           NULL, '9000000012', NULL,         NULL,                'Relief Road',                    'Ahmedabad',   '24', TRUE,  FALSE, FALSE, FALSE, NULL, 0, 0),
    -- Another state (Maharashtra): IGST from MAIN, CGST + SGST from MUM
    ('CUST-008', 'Harpreet Kaur',         NULL, '9000000008', NULL,         NULL,                'Linking Road, Bandra',           'Mumbai',      '27', TRUE,  FALSE, FALSE, FALSE, NULL, 0, 0),
    -- B2B customers with GSTIN and credit / metal limits (CUST-009 also sells to us: two roles)
    ('CUST-009', 'Shree Ganesh Jewellers', 'Shree Ganesh', '9000000009', NULL, NULL,              'Manek Chowk',                    'Ahmedabad',   '24', TRUE,  TRUE,  FALSE, FALSE, '24AAKFS1234L1Z2', 500000.00, 100.000),
    ('CUST-010', 'Lakshmi Gold Palace',   NULL, '9000000010', NULL,         NULL,                'Laxmi Road',                     'Pune',        '27', TRUE,  FALSE, FALSE, FALSE, '27AAFCL5678M1Z9', 300000.00,  50.000),
    -- Inactive customer (discontinued below): must not be offered in lookups
    ('CUST-011', 'Dinesh Trivedi',        NULL, '9000000011', NULL,         NULL,                NULL,                             'Ahmedabad',   '24', TRUE,  FALSE, FALSE, FALSE, NULL, 0, 0),
    -- Suppliers
    ('SUP-001', 'Rajesh Bullion & Ornaments Pvt Ltd', 'Rajesh Bullion', '07940000001', NULL, NULL, 'Ratanpole',              'Ahmedabad',   '24', FALSE, TRUE,  FALSE, FALSE, '24AABCR4321P1Z6', 0, 0),
    ('SUP-002', 'Mumbai Chain Manufacturers',  NULL, '02240000002', NULL,   NULL,                'Dagina Bazaar',                  'Mumbai',      '27', FALSE, TRUE,  FALSE, FALSE, '27AADCM8765Q1Z3', 0, 0),
    ('SUP-003', 'Kolkata Fine Jewels',         NULL, '03340000003', NULL,   NULL,                'Bowbazar',                       'Kolkata',     '19', FALSE, TRUE,  FALSE, FALSE, '19AAECK2468R1Z1', 0, 0),
    -- Karigars (labour)
    ('KAR-001', 'Bapi Karmakar',          NULL, '9000000021', NULL,         NULL,                'Workshop 4, Manek Chowk',        'Ahmedabad',   '24', FALSE, FALSE, TRUE,  FALSE, NULL, 0, 25.000),
    ('KAR-002', 'Sujoy Das',              NULL, '9000000022', NULL,         NULL,                'Workshop 9, Manek Chowk',        'Ahmedabad',   '24', FALSE, FALSE, TRUE,  FALSE, NULL, 0, 15.000),
    -- Hallmarking centre
    ('HMC-001', 'Ahmedabad Hallmarking Centre', NULL, '07940000031', NULL,  NULL,                'C.G. Road',                      'Ahmedabad',   '24', FALSE, FALSE, FALSE, TRUE,  '24AAFCA1357S1Z8', 0, 0)
ON CONFLICT DO NOTHING;

UPDATE core.parties
SET is_active = FALSE, discontinued_at = NOW(), discontinued_by = 'admin'
WHERE party_code = 'CUST-011' AND is_active;

-- 4. Rates for all branches: yesterday 11:00 IST and today 10:00 IST (or now, if earlier), per gram.
--    Only for a purity with no rate yet: daily_rates is add-only, so a re-run must not stack rows.
WITH day AS (
    SELECT (NOW() AT TIME ZONE 'Asia/Kolkata')::date AS today
), r (code, sell_y, buy_y, sell_t, buy_t) AS (
    VALUES
        ('AU999', 13180.0000, 13030.0000, 13250.0000, 13100.0000),
        ('AU995', 13115.0000, 12965.0000, 13185.0000, 13035.0000),
        ('AU916', 12075.0000, 11885.0000, 12140.0000, 11950.0000),
        ('AU750',  9885.0000,  9700.0000,  9940.0000,  9750.0000),
        ('AU585',  7710.0000,  7510.0000,  7750.0000,  7550.0000),
        ('AG999',   172.5000,   165.5000,   175.0000,   168.0000),
        ('AG925',   159.5000,   152.5000,   162.0000,   155.0000),
        ('PT950',  4150.0000,  3900.0000,  4200.0000,  3950.0000)
)
INSERT INTO core.daily_rates (branch_id, purity_id, effective_from, sell_rate_per_gram, buy_rate_per_gram)
SELECT NULL, m.id, x.effective_from, x.sell, x.buy
FROM r
JOIN core.metal_purities m ON m.code = r.code
CROSS JOIN day
CROSS JOIN LATERAL (VALUES
        (((day.today - 1) + TIME '11:00') AT TIME ZONE 'Asia/Kolkata', r.sell_y, r.buy_y),
        (LEAST(NOW(), (day.today + TIME '10:00') AT TIME ZONE 'Asia/Kolkata'), r.sell_t, r.buy_t)
     ) AS x (effective_from, sell, buy)
WHERE NOT EXISTS (SELECT 1 FROM core.daily_rates d WHERE d.purity_id = m.id);

-- 5. Stock: IN_STOCK tags with stones, HUIDs and their ENTRY movement, written the way TagService writes them
--    (number from the category prefix's series, net = gross - stones, fine = round(net x touch / 100, 3)).
DROP TABLE IF EXISTS pg_temp.demo_tag, pg_temp.demo_stone;
CREATE TEMP TABLE demo_tag (
    seq       INT, branch TEXT, category TEXT, purity TEXT, gross NUMERIC(12, 3),
    mk_type   TEXT, mk_value NUMERIC(14, 4),         -- NULL = the category's default making
    huids     TEXT[], supplier TEXT, cost NUMERIC(14, 2), days_ago INT, remarks TEXT
) ON COMMIT DROP;

CREATE TEMP TABLE demo_stone (
    seq INT, line_no SMALLINT, stone TEXT, pieces INT, weight NUMERIC(12, 3), unit TEXT, rate NUMERIC(12, 4)
) ON COMMIT DROP;

INSERT INTO demo_tag VALUES
    -- MAIN: plain gold
    ( 1, 'MAIN', 'RING',     'AU916',  4.250, NULL,       NULL, '{HX1A01}',        'SUP-001',  NULL,    40, NULL),
    ( 2, 'MAIN', 'RING',     'AU916',  6.180, NULL,       NULL, '{HX1A02}',        'SUP-001',  71500.00, 35, NULL),
    ( 4, 'MAIN', 'RING',     'AU916',  5.035, 'FIXED', 1500.00, '{HX1A04}',        'SUP-001',  NULL,    20, 'Fixed making'),
    (20, 'MAIN', 'RING',     'AU916',  7.777, NULL,       NULL, '{HX1A05}',        'SUP-001',  NULL,     5, NULL),
    ( 5, 'MAIN', 'CHAIN',    'AU916', 12.480, NULL,       NULL, '{HX1B01}',        'SUP-002',  NULL,    30, NULL),
    ( 6, 'MAIN', 'CHAIN',    'AU916', 20.115, 'PERCENT', 6.500, '{HX1B02}',        'SUP-002', 248000.00, 30, 'Lower making %'),
    ( 7, 'MAIN', 'CHAIN',    'AU750',  8.760, NULL,       NULL, '{HX1B03}',        'SUP-002',  NULL,    25, NULL),
    ( 8, 'MAIN', 'BANGLE',   'AU916', 15.640, NULL,       NULL, '{HX1C01,HX1C02}', 'SUP-001',  NULL,    60, 'Pair: two HUIDs'),
    ( 9, 'MAIN', 'BANGLE',   'AU916', 24.300, NULL,       NULL, '{HX1C03,HX1C04}', 'SUP-001',  NULL,    60, 'Pair: two HUIDs'),
    (19, 'MAIN', 'BANGLE',   'AU916', 11.905, NULL,       NULL, NULL,              'SUP-001',  NULL,     2, 'No HUID yet (HUID_MISSING warning)'),
    (12, 'MAIN', 'EARRING',  'AU916',  3.880, NULL,       NULL, '{HX1E01}',        'SUP-003',  NULL,    15, NULL),
    (14, 'MAIN', 'PENDANT',  'AU916',  2.950, NULL,       NULL, '{HX1F01}',        'SUP-003',  NULL,    15, NULL),
    -- MAIN: with stones
    ( 3, 'MAIN', 'RING',     'AU750',  3.420, NULL,       NULL, '{HX1A03}',        'SUP-003',  NULL,    10, 'Diamond ring'),
    (10, 'MAIN', 'NECKLACE', 'AU916', 32.870, NULL,       NULL, '{HX1D01}',        'SUP-003',  NULL,    45, 'Ruby necklace'),
    (11, 'MAIN', 'NECKLACE', 'AU916', 45.210, NULL,       NULL, '{HX1D02}',        'SUP-003',  NULL,    45, 'Pearl necklace'),
    (13, 'MAIN', 'EARRING',  'AU750',  4.120, NULL,       NULL, '{HX1E02}',        'SUP-003',  NULL,    12, 'Diamond + CZ'),
    (15, 'MAIN', 'PENDANT',  'AU750',  3.300, NULL,       NULL, '{HX1F02}',        'SUP-003',  NULL,     8, 'Solitaire'),
    (16, 'MAIN', 'PENDANT',  'AU585',  2.100, NULL,       NULL, '{HX1F03}',        'SUP-003',  NULL,     8, '14K with CZ'),
    -- MAIN: silver (no HUID needed)
    (17, 'MAIN', 'S_ANKLET', 'AG925', 38.500, NULL,       NULL, NULL,              'SUP-002',  NULL,    20, NULL),
    (18, 'MAIN', 'S_ANKLET', 'AG925', 52.750, NULL,       NULL, NULL,              'SUP-002',  NULL,    20, 'With beads'),
    -- MUM: a few pieces of the other branch (MAIN must not see or sell them)
    (21, 'MUM',  'RING',     'AU916',  4.780, NULL,       NULL, '{HX2A01}',        'SUP-002',  NULL,    10, NULL),
    (22, 'MUM',  'CHAIN',    'AU916', 15.330, NULL,       NULL, '{HX2B01}',        'SUP-002',  NULL,    10, NULL),
    (23, 'MUM',  'BANGLE',   'AU916', 18.420, NULL,       NULL, '{HX2C01,HX2C02}', 'SUP-002',  NULL,    10, 'Pair: two HUIDs'),
    (24, 'MUM',  'PENDANT',  'AU750',  2.880, NULL,       NULL, '{HX2F01}',        'SUP-003',  NULL,    10, 'Diamond pendant');

INSERT INTO demo_stone VALUES
    ( 3, 1, 'DIA',   12, 0.360, 'CT', 65000.0000),
    (10, 1, 'RUBY',  24, 1.800, 'CT',  2500.0000),
    (10, 2, 'CZ',    30, 0.600, 'CT',      NULL),
    (11, 1, 'PEARL', 40, 6.400, 'G',    150.0000),
    (13, 1, 'DIA',    2, 0.200, 'CT', 70000.0000),
    (13, 2, 'CZ',    10, 0.500, 'CT',      NULL),
    (15, 1, 'DIA',    1, 0.150, 'CT', 80000.0000),
    (16, 1, 'CZ',     5, 0.250, 'CT',      NULL),
    (18, 1, 'BEADS', 20, 2.400, 'G',     10.0000),
    (24, 1, 'DIA',    3, 0.090, 'CT', 60000.0000);

DO $$
DECLARE
    r        RECORD;
    v_stone  NUMERIC(12, 3);
    v_net    NUMERIC(12, 3);
    v_fine   NUMERIC(12, 3);
    v_no     BIGINT;
    v_tag_id BIGINT;
    v_today  DATE := (NOW() AT TIME ZONE 'Asia/Kolkata')::date;
BEGIN
    IF EXISTS (SELECT 1 FROM inventory.tag) THEN
        RETURN; -- stock already there (yours or an earlier run): leave it alone
    END IF;

    FOR r IN
        SELECT t.*, b.id AS branch_id, c.id AS category_id, c.tag_prefix,
               COALESCE(t.mk_type, c.default_making_type) AS making_type,
               COALESCE(t.mk_value, c.default_making_value) AS making_value,
               m.id AS purity_id, m.touch_percent, p.id AS supplier_id
        FROM demo_tag t
        JOIN core.branches b ON b.code = t.branch
        JOIN inventory.item_category c ON c.code = t.category
        JOIN core.metal_purities m ON m.code = t.purity
        LEFT JOIN core.parties p ON p.party_code = t.supplier
        ORDER BY t.seq
    LOOP
        -- Each stone line rounded to grams first, then summed (D5).
        SELECT COALESCE(sum(CASE s.unit WHEN 'CT' THEN round(s.weight * 0.2, 3) ELSE s.weight END), 0)
        INTO v_stone FROM demo_stone s WHERE s.seq = r.seq;
        v_net  := r.gross - v_stone;
        v_fine := round(v_net * r.touch_percent / 100, 3);

        INSERT INTO inventory.tag_number_series (prefix, last_no) VALUES (r.tag_prefix, 1)
        ON CONFLICT (prefix) DO UPDATE SET last_no = inventory.tag_number_series.last_no + 1
        RETURNING last_no INTO v_no;

        INSERT INTO inventory.tag (tag_no, branch_id, category_id, purity_id, touch_percent, gross_wt, stone_wt, net_wt,
                                   fine_wt, making_type, making_value, supplier_id, cost_amount, received_on, remarks)
        VALUES (r.tag_prefix || CASE WHEN v_no < 100000 THEN lpad(v_no::text, 5, '0') ELSE v_no::text END,
                r.branch_id, r.category_id, r.purity_id, r.touch_percent, r.gross, v_stone, v_net,
                v_fine, r.making_type, r.making_value, r.supplier_id, r.cost, v_today - r.days_ago, r.remarks)
        RETURNING id INTO v_tag_id;

        INSERT INTO inventory.tag_stone (tag_id, line_no, stone_type_id, pieces, weight, weight_unit, weight_g, rate, amount)
        SELECT v_tag_id, s.line_no, st.id, s.pieces, s.weight, s.unit,
               CASE s.unit WHEN 'CT' THEN round(s.weight * 0.2, 3) ELSE s.weight END,
               s.rate, COALESCE(round(s.weight * s.rate, 2), 0)
        FROM demo_stone s
        JOIN inventory.stone_type st ON st.code = s.stone
        WHERE s.seq = r.seq;

        INSERT INTO inventory.tag_huid (tag_id, huid)
        SELECT v_tag_id, h FROM unnest(r.huids) AS h;

        INSERT INTO inventory.stock_movement (tag_id, movement_type, from_branch_id, to_branch_id, gross_wt, net_wt, fine_wt)
        VALUES (v_tag_id, 'ENTRY', NULL, r.branch_id, r.gross, v_net, v_fine);
    END LOOP;
END;
$$;

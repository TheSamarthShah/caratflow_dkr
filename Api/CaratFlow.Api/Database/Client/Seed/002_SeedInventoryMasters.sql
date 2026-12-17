-- ============================================================================
-- Starter item categories and stone types (migration 110). Idempotent (run always): ON CONFLICT DO NOTHING,
-- so a shop's own changes to these rows (name, prefix, making, is_active) are never overwritten.
-- ============================================================================

INSERT INTO inventory.item_category (code, name, metal_type, tag_prefix, default_making_type, default_making_value)
VALUES
    ('RING',     'Ring',            'GOLD',   'RG', 'PER_GRAM', 450),
    ('CHAIN',    'Chain',           'GOLD',   'CH', 'PERCENT',  8),
    ('BANGLE',   'Bangle',          'GOLD',   'BG', 'PER_GRAM', 400),
    ('NECKLACE', 'Necklace',        'GOLD',   'NK', 'PERCENT',  12),
    ('EARRING',  'Earrings (pair)', 'GOLD',   'ER', 'PER_GRAM', 500),
    ('PENDANT',  'Pendant',         'GOLD',   'PD', 'PER_GRAM', 500),
    ('S_ANKLET', 'Silver anklet',   'SILVER', 'SA', 'PER_GRAM', 15)
ON CONFLICT (code) DO NOTHING;

INSERT INTO inventory.stone_type (code, name, default_unit)
VALUES
    ('DIA',   'Diamond', 'CT'),
    ('RUBY',  'Ruby',    'CT'),
    ('EMR',   'Emerald', 'CT'),
    ('CZ',    'CZ',      'CT'),
    ('PEARL', 'Pearl',   'G'),
    ('BEADS', 'Beads',   'G')
ON CONFLICT (code) DO NOTHING;

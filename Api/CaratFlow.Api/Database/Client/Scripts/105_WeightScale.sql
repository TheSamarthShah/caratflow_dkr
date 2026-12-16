-- ============================================================================
-- D5: weights are NUMERIC(12,3) grams, money NUMERIC(14,2).
-- Every NUMERIC column before this script (002_CoreTables):
--   core.parties.metal_limit_grams              (12,4) weight  -> (12,3)   <- this script
--   core.parties.credit_limit_inr               (14,2) money   ok
--   core.daily_rates.sell/buy_rate_per_gram     (12,4) rate    kept: a rate is not money; per-kg silver
--                                                              quotes need 3+ decimals per gram (D5)
--   core.metal_purities.touch_percent           (6,3)  purity  not a weight
--   core.units.conversion_to_grams              (12,6) factor  not a weight
--   core.tax_rules.cgst/sgst/igst_percent       (5,2)  percent not money
-- ============================================================================

-- Never silently round stored data: refuse if any value would lose its 4th decimal.
DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM core.parties WHERE metal_limit_grams <> round(metal_limit_grams, 3)) THEN
        RAISE EXCEPTION 'core.parties.metal_limit_grams has values with 4 decimals: fix them before narrowing to NUMERIC(12,3).';
    END IF;
END;
$$;

ALTER TABLE core.parties
    ALTER COLUMN metal_limit_grams TYPE NUMERIC(12, 3);

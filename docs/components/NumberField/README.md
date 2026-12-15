A Field for weights, money and percentages: right-aligned tabular numerals, with units as affixes.

**Provides:** a `FieldDef` with `scale` (decimals) and an optional unit.

**Display:**
- Show the raw value while focused and the formatted value after blur (`24.560`, `1,500.00`). Select all on focus, so typing replaces the value.
- Accept Indian grouping and stray commas when typing ("1,23,456.78").
- Affixes: `₹` before money, `g` / `%` / `/10g` after. Affixes are `cf-ink-subtle` and never part of the stored value.

**Rules:**
- Too many decimals is a validation error, not a silent round: weights have 3, money 2.
- Read-only numbers (rates, calculated weights) use the read-only style with the same alignment.

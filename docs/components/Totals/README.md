The right-hand rail on a document screen: metal weights first, then the value build-up, GST, deductions, the net payable, and payments. Visible at all times; it never scrolls away.

**Provides:** a list of totals items from the template config (aggregates over parts and formulas over other items), and the payment lines.

**Order:**
1. Net and fine weight as `cf-stat` tiles.
2. Value build-up (metal, making, stone).
3. Taxable value.
4. CGST and SGST, or IGST for another state.
5. Deductions (old gold, scheme).
6. Round off.
7. **Net payable** in `cf-amount-xl`.
8. Payment split and balance.

**Rules:**
- All figures `cf-figure` with tabular numerals, labels `cf-ink-muted`.
- Deductions start with "Less" and use `cf-success` with a `−` sign.
- **Balance:** zero shows `check_circle` in `cf-success`; a non-zero balance shows in `cf-error` and blocks save.
- GST rates come from tax rules (`ctx_cgstRate`), never hard-coded. The server recomputes every figure on save.

The table for lists, line items and reports: bordered cells, zebra rows, sticky header and totals footer, and one active cell editor that fits its cell exactly.

**Provides:** a `GridDef` (columns referencing `FieldDef`s), rows, mode, and optional server errors keyed by `cellKey(rowKey, field)`.

**Columns:**
- Headers are `cf-label` on `cf-surface-sunken`, numeric ones right-aligned.
- The sort arrow shows only on sorted columns, in `cf-primary`. The filter icon appears on hover and stays visible, in `cf-primary`, while a filter is active.
- The row-number column (`cf-col--rownum`) is `cf-ink-subtle`.
- Calculated columns (`cf-col--calc`) sit on `cf-surface-sunken` with semibold figures, so the clerk sees which columns they can't type into.

**Cell states** (they override zebra and hover):
- `is-dirty`: `cf-dirty-bg`.
- `is-machine`: `cf-ai-marker` bar.
- `is-error`: `cf-error` ring plus a corner flag; the reason is in the tooltip and the error summary.
- `is-active`: `cf-primary` ring.
- `is-editing`: zero padding, with a bare `cf-cell-input` filling the cell at `cf-row-height`. The row **must not** change height or width when editing starts.

**Rows:**
- Document grids end with one trailing draft row (`cf-row--draft`) whose placeholder says what to do ("Scan tag or type tag no…").
- Selected rows are `cf-primary-soft`.
- An empty grid shows `cf-grid__empty`: an icon, one line and the key to start.

**Footer:** a "Total · n lines" label, then a sum per column that has `summary`, over the filtered rows. Weighted averages (purity) stay weighted.

**Don't:** put a `mat-form-field` in a cell, or show the filter button on every header all the time.

A report screen rendered from JSON: a filter panel, a server-side grid with grouping and totals, and export.

**Regions → config keys:**
- `title` → screen bar.
- `filter` → a `FormLayout` (required filters marked).
- `grid` → a server-mode `GridDef` with a totals footer.
- `export[]` → the Excel and PDF buttons.

```json
{
  "template": "report",
  "id": "stock.summary",
  "title": "STOCK_SUMMARY",
  "data": "reports.stockSummary",
  "filter": { "sections": [{ "columns": 5, "fields": ["asOnDate", "branchId", "metal", "purity", "groupBy"] }] },
  "grid": {
    "data": "server", "totals": true,
    "columns": [{ "field": "itemGroup" }, { "field": "purity" }, { "field": "pieces", "summary": "sum" }, { "field": "grossWt", "summary": "sum", "sortable": true }, { "field": "netWt", "summary": "sum" }, { "field": "fineWt", "summary": "sum" }, { "field": "avgAgeDays", "summary": "weightedAvg", "summaryWeight": "pieces" }]
  },
  "drill": { "action": "open", "screen": "stock.tags", "pass": ["itemGroup", "purity"] },
  "export": ["excel", "pdf"]
}
```

**Rules:**
- Ctrl+Enter runs. The screen bar subtitle restates the applied filters ("as on 16/12/2026 · Main Showroom"), so a printout or screenshot explains itself.
- Totals come from the server for server-mode grids. Weighted averages stay weighted.
- Enter on a row drills down to the screen named in `drill`, passing the row's keys as filters.

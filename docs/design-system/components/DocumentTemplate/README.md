> **Layout reference only** (`docs/decisions.md`, D8). The billing counter is hand-built; there is no `cf-document-screen`. The JSON below shows which region holds what, not a config that is rendered.

A document screen: a header form, one or more line grids and a totals rail. Used for sales bills, purchases, estimates and karigar issue/receipt.

**Regions → config keys** (dashed tags in the preview):
- `title` and `mode` → screen bar.
- `actions[]` → buttons and shortcuts.
- `header` → a `FormLayout` over the header entity.
- `lines` and extra `parts[]` → `GridDef`s.
- `totals` → the rail.

```json
{
  "template": "document",
  "id": "sales.bill",
  "title": "SALES_BILL",
  "data": "sales.bill",
  "header": {
    "entity": "saleHeader",
    "layout": { "sections": [{ "columns": 6, "fields": [{ "name": "partyId", "span": 2 }, "partyPhone", "billDate", "salesperson", "pan"] }] }
  },
  "lines": {
    "entity": "saleLine", "editable": true, "showRowNumbers": true,
    "columns": [
      { "field": "tagId", "editable": true, "frozen": "start" },
      { "field": "item" }, { "field": "purity" },
      { "field": "grossWt", "editable": true, "summary": "sum" },
      { "field": "stoneWt", "editable": true, "summary": "sum" },
      { "field": "netWt", "summary": "sum" }, { "field": "fineWt", "summary": "sum" },
      { "field": "makingPerGram", "editable": true },
      { "field": "stoneValue", "editable": true, "summary": "sum" },
      { "field": "amount", "summary": "sum" }
    ]
  },
  "parts": [{ "id": "exchange", "title": "OLD_GOLD_EXCHANGE", "collapsed": true, "grid": { "entity": "exchangeLine", "editable": true } }],
  "context": { "rate22": "header.rate22", "rate18": "header.rate18", "cgstRate": "tax.cgst", "sgstRate": "tax.sgst" },
  "totals": [
    { "id": "netWt", "label": "NET_WT", "sum": "lines.netWt", "scale": 3, "unit": "g", "style": "stat" },
    { "id": "fineWt", "label": "FINE_WT", "sum": "lines.fineWt", "scale": 3, "unit": "g", "style": "stat" },
    { "id": "taxable", "label": "TAXABLE", "sum": "lines.amount", "scale": 2 },
    { "id": "cgst", "label": "CGST", "formula": "round(taxable * ctx_cgstRate / 100, 2)" },
    { "id": "sgst", "label": "SGST", "formula": "round(taxable * ctx_sgstRate / 100, 2)" },
    { "id": "exchange", "label": "LESS_OLD_GOLD", "sum": "exchange.value", "style": "less" },
    { "id": "payable", "label": "NET_PAYABLE", "formula": "round(taxable + cgst + sgst - exchange, 0)", "style": "grand" }
  ],
  "actions": ["save", "savePrint", "hold"]
}
```

**The template owns:**
- mode and the screen bar
- loading and saving through the named data source: **one** request, one database transaction for header + lines + parts
- error routing (`lines.add[2].grossWt`)
- the totals rail and local drafts
- F6 between parts and the status bar keys

**Rules:**
- Lines are the primary area. The header is at most 2 rows.
- Extra parts (exchange, payments) are collapsible panels inside the lines region.
- Totals use the same formula engine as fields: no code in JSON, and the server recomputes everything.

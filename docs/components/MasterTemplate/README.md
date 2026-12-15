A master-data screen rendered from JSON: search and quick filters, a list grid, and a detail form in a right drawer. Used for parties, items, purities, users and tax rules.

**Regions → config keys:**
- `title` and `actions[]` → screen bar.
- `filter` → the search box plus quick filters.
- `list` → a server-mode `GridDef`.
- `form` → a `FormLayout` in the `cf-rail-width` drawer, which opens in Detail and switches to Edit with Enter or F2. Ctrl+N gives Add, Ctrl+D Copy.

```json
{
  "template": "master",
  "id": "core.parties",
  "title": "PARTIES",
  "entity": "party",
  "data": "core.parties",
  "filter": { "search": ["code", "name", "phone"], "quick": { "field": "partyType", "options": ["ALL", "CUSTOMER", "SUPPLIER", "KARIGAR"] } },
  "list": {
    "data": "server", "selection": "single", "rowActions": ["edit", "copy"],
    "columns": [{ "field": "code", "sortable": true }, { "field": "name", "sortable": true, "filterable": true }, { "field": "phone" }, { "field": "city", "filterable": true }, { "field": "partyType" }, { "field": "metalBalance" }, { "field": "cashBalance" }]
  },
  "form": { "sections": [{ "columns": 2, "fields": ["code", "partyType", { "name": "name", "span": 2 }, "phone", "city", "metalLimit", "wastagePct", { "name": "address", "span": 2 }] }] },
  "actions": ["new", "export"]
}
```

**Rules:**
- The list and the drawer stay side by side. Arrow keys in the list update the drawer in Detail mode.
- An unsaved Edit blocks moving to another row until it's saved or cancelled.
- Wider masters, with more than about 12 fields, open the form full width in place of the list, with Esc returning to the list at the same row.

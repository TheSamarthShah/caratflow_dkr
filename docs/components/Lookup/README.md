Picks a record from a server-registered list. Fastest path first: an exact code, phone number or barcode plus Enter resolves straight away; typing shows the top matches; F2 opens the full search dialog.

**Provides:** a `LookupDef` (id, valueField, displayField, codeField, map) and a `CfLookupSource` injected by the app.

**Display:**
- Once resolved, the name shows with its code in a `cf-lookup__code` chip, so the clerk can confirm the right Meena.
- The match list (`cf-menu`) shows three columns (code, name, phone), with the typed text in bold. The footer lists the keys. The active row is `cf-primary-soft`.
- Not found: error state with the exact text that failed and where it searched ("No tag TG-99999 in this branch").

**Rules:**
- Editing the text after a pick clears the stored id and every mapped field.
- The search icon is a suffix `cf-btn--icon` with an `aria-label`. F2 does the same.
- In a grid cell, the same component renders as a bare `cf-cell-input` with the list below the cell.

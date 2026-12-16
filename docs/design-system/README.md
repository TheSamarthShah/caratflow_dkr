CaratFlow is a keyboard-first ERP for Indian jewellers, used all day at billing counters on modest PCs in bright showrooms. Every rule below serves three things: **the clerk always knows where they can type, figures are read at a glance, and nothing moves under their fingers.** The same tokens and components power `@cf/ui` (the reusable library) and every screen built from its JSON-driven templates.

## Content fundamentals

- **Plain counter language, sentence case.** "Save bill", "Read scale", "Old gold exchange". Never title case, never ALL CAPS except the mode badges (`NEW`, `EDIT`, `VIEW`).
- **Trade words stay trade words.** Use what jewellers say: *net wt*, *fine wt*, *touch*, *making*, *karigar*, *HUID*, *bhav*. Don't translate them into accounting jargon.
- **Speak to the clerk as "you", never "we".** Error messages say what is wrong and what fixes it, in one line: "HUID must be 6 letters or digits", "Required above ₹2,00,000". Never "Invalid input" or "Something went wrong".
- **No emoji, no exclamation marks.** Success is a quiet status (`cf-badge--saved`, the status bar), not a celebration.
- **All UI text comes from the message dictionary** through `cfText` / `| msg`. The words in these previews are the English defaults; Gujarati and Hindi must fit the same space, so never size a control to its English label.

## Numbers, money and weights

- **Every figure uses tabular numerals** (`.cf-num`, `cf-figure`, `cf-cell` cells marked numeric) and is right-aligned, so decimals line up down a column.
- **Indian digit grouping (en-IN):** `2,63,870.65`, not `263,870.65`.
- **Fixed decimals by kind, always shown in full:** weights 3 (`24.560 g`), money 2 (`46,938.25`), purity/percent 2 (`91.60 %`), rates per 10 g as money. Never trim trailing zeros: `24.5` in a weight column reads like a typo.
- **Units live in affixes, not in the value:** `₹` before money in inputs, `g` / `%` after. In grids the unit goes in the column header ("Amount ₹", "Gross wt").
- **Negative = owed.** Show a leading minus (`-152.380`). Show a deduction on a document as `− 70,725.00` in `cf-success`, labelled with what it is ("Less old gold · 10.250 g").
- **The net payable is the one `cf-amount-xl` figure on a screen.** Nothing else gets that size.

## Visual foundations

### Colour
- **Grounds:** `cf-surface-page` behind everything; panels, inputs and grid bodies on `cf-surface`. Every text colour reads on both.
- **Where you can type vs where you can't** is the most important distinction in the product:
  - Editable inputs: `cf-surface` with a `cf-line-strong` border.
  - Read-only and calculated values: **no border**, `cf-surface-sunken` ground, `cf-figure` weight. Calculated values also show a small `function` icon in `cf-ink-subtle`.
  - Calculated grid columns: the whole column on `cf-surface-sunken` with semibold figures.
- **State colours, each meaning exactly one thing:**
  - `cf-dirty-bg`: changed since load (Edit mode only).
  - `cf-ai-marker`: a 3px left bar for a value from AI, scale or barcode that a person hasn't confirmed. Always paired with the `cf-confirm` chip in forms.
  - `cf-error`: invalid. A border/ring plus a message or tooltip, never colour alone.
  - `cf-primary`: focus and the active cell.
  - Never reuse these for decoration.
- **Brand colours:** `cf-primary` (deep teal) for actions, focus and selection. Gold belongs to metal: `cf-gold` / `cf-gold-soft` only for rates and the Edit badge; `cf-gold-fill` only for the brand mark and the active nav accent. `cf-shell` is the top bar and nav rail only.
- **Contrast:** every text pair named in a token's usage note is at least 4.5:1, and input borders, focus rings and markers at least 3:1. Don't put text on `cf-gold-fill` or `cf-line`.

### Type
- **One family: the system UI stack** (`--font-sans`: Segoe UI on Windows counters). It needs no download, renders instantly on old PCs, and falls back to Nirmala UI / Noto for Gujarati and Hindi.
- **The scale is deliberately small:**
  - `cf-body` (14px) for input values
  - `cf-cell` (13px) for grid cells
  - `cf-label` (12px) for labels and headers
  - `cf-caption` (11px) for hints and errors
  - `cf-title-md` for panel titles, `cf-title-lg` for the screen title
- **Labels sit above inputs**, never floating inside them, so a filled form reads like a printed bill.

### Space, size and layout
- **One control height:** `cf-control-height` (32px) for every input, select, lookup and button. It equals `cf-row-height`, which is why a grid cell editor fits its cell exactly and rows never jump.
- **Spacing steps:** `cf-space-1` (label to input), `cf-space-2` (form rows), `cf-space-3` (form columns), `cf-space-4` (panel padding and gaps between panels), `cf-space-5` (between screen regions). Don't use values in between.
- **Screens are panels on the page ground,** arranged by a template (see Templates). One primary work area per screen. The document header is at most 2 rows of fields. Totals sit in a `cf-rail-width` rail on the right that never scrolls away.
- **The active part** of a multi-part screen gets `cf-panel--focused` (a primary border), so the clerk sees where F6 has taken them.

### Borders, radii, shadows
- **Borders do the separating.** `cf-line` for panel edges and grid cells; `cf-shadow-panel` is barely there. `cf-shadow-popover` is only for things that float: menus, the lookup list, toasts, dialogs.
- **Radii:** `cf-radius-sm` for controls and chips, `cf-radius-md` for panels, menus and banners, `cf-radius-lg` for dialogs only. Grid cells are square.

### Motion
- **None in the working area.** No animated rows, no sliding panels, no field transitions: on a slow PC, animation reads as lag. Popovers and toasts appear instantly. Material's ripple is turned off.

### States
- **Focus:** a 2px `cf-primary` outline on any control; a 2px inset `cf-primary` ring on the active grid cell; `cf-primary` border plus a 1px ring on a focused input.
- **Disabled buttons:** 45% opacity, plus a tooltip saying why.
- **Hover:** grid rows go to `cf-surface-sunken` (state colours still win). Buttons darken.

## Keyboard is part of the design

- **Every action shows its shortcut** in a `cf-kbd` on the button, and every panel shows its jump key (`Alt+1`…).
- **The status bar always lists 5–6 keys for the focused part.** Update it when focus moves between parts.
- **Enter moves forward through fields;** Enter on the blank trailing line moves to totals/payment. Shortcuts follow the library keymap (F2 search, F4 scale, F6 next part, F10 save, Ctrl+Ins / Ctrl+Del lines, Ctrl+Z undo delete).

## Iconography

- **Material Symbols Outlined,** weight 400, optical size 20, unfilled. In previews it loads from Google Fonts. **The app must self-host it** (the `material-symbols` npm package) so counters work offline. Render with `<mat-icon fontSet="material-symbols-outlined">`.
- **18px in controls, 16px (`cf-icon--sm`) inside buttons and fields.** Icons take the text colour of their context, never a colour of their own, except state icons (`error` in `cf-error`, `check_circle` filled in `cf-success`).
- **Icon plus word for primary actions;** icon-only buttons (`cf-btn--icon`) always have an `aria-label` and a tooltip. No hand-drawn SVG paths.
- **Names used:**
  - actions: `save`, `print`, `add`, `delete`, `edit`, `content_copy`, `search`, `filter_alt`, `arrow_upward` / `arrow_downward`
  - machine input: `scale`
  - calculated value: `function`
  - feedback: `error`, `history`, `check_circle`
  - nav rail: `point_of_sale`, `shopping_bag`, `inventory_2`, `handyman`, `account_balance`, `bar_chart`
- **There is no logo yet.** The brand mark is a `cf-gold-fill` diamond square (`cf-brand__mark`) beside the name set in plain type. Replace it when a real logo exists.

## Templates and JSON configuration

Masters, lists and reports are JSON configs rendered by a template:

- **`cf-master-screen`:** search, list grid, detail drawer.
- **`cf-report-screen`:** filters, grid, export.

The billing counter is hand-built (see `docs/decisions.md`, D8). **DocumentTemplate** (header form, lines grid(s), totals rail) is kept as the layout reference for that screen, not as a JSON template.

The template previews label each region with the config key that drives it. Fields are defined once per entity (`FieldDef`) and referenced by name. Each template's README has a full config example.

## Consuming in Angular

- **Load order:** `tokens.css`, then the component styles ported into `projects/cf-ui` (one SCSS partial per component, same class names), then Angular Material.
- **Material has to give way** to these components:
  - set `appearance: 'outline'` and `subscriptSizing: 'dynamic'`
  - hide the floating label (we render `cf-field__label` above)
  - map Material's system tokens to ours (`--mat-sys-primary: var(--cf-primary)`, `--mat-sys-surface: var(--cf-surface)`, `--mat-sys-error: var(--cf-error)`)
  - turn ripples off
- **Grid cell editors are bare inputs** styled `cf-cell-input`, never a full `mat-form-field`.

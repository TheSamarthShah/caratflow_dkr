# cf-ui — design spec

A reusable, metadata-driven kit for building ERP screens: **define a field once, use it in forms, grids, filters, lookups and AI**.
Lives in `projects/cf-ui`. Contains no CaratFlow code and no jewellery terms. The app plugs in text, data, logging and domain editors.

Replaces the earlier FormColumn / GridColumn / FilterColumn model (too many overlapping flags, the same field defined three times, callbacks mixed into metadata).

---

## 0. Principles

1. **One field definition, many surfaces.** A `FieldDef` says what the data *is*. Forms, grids and filters only say *where and how* to show it, by referencing field names.
2. **Metadata is plain JSON.** No functions inside definitions, so they can come from TS today and the DB or an AI tomorrow. Behaviour goes in registries and screen hooks.
3. **Rules live in the engine, not the components.** Components render `engine` state and call `engine` writes. Nothing else.
4. **Extend by registering, not by editing.** New field types, formats, validators, option sources and the lookup source are registered by the app. The library code is never edited for a project.
5. **Fast on weak hardware.** Read-only cells are plain text. Only the focused grid cell gets a real editor. Every row view model is precomputed with `computed()`. Lists use `@for (…; track rowKey)`.
6. **Keyboard first, AI ready.** Visual order = DOM order = Enter order. Every screen action is a registered `ScreenAction`. Every write goes through one path tagged with its source.
7. **Components never touch APIs.** cf-form and cf-grid get data through inputs and hand changes back to their parent through `model()`, outputs and a small public method surface. Loading, saving, totals across parts and error routing belong to the **screen template** that hosts them.
   Exception, made on purpose: `cf-lookup` and async `options` fetch their own search results through an injected provider (`CfLookupSource` / option sources). Wiring a search event through the parent for every lookup field would mean boilerplate on every screen. They only *search*, they never save.

---

## 1. Folder layout

```
projects/cf-ui/src/
  core/                 plain TS, no templates (entry @cf/ui/core)
    models/             field.ts, layout.ts, grid.ts, filter.ts, screen.ts, save-obj.ts, message.ts
    engine/             decimal, formula, calculation-graph, field-state, validation,
                        normalize, form-engine, grid-change-tracker, grid-query
    registry/           editors, formatters, validators, option sources (tokens + provide* fns)
    tokens.ts           CF_TEXT_RESOLVER, CF_ERROR_LOGGER, CF_LOCALE, CF_KEYMAP
  text/                 cfText pipe
  date/                 DateOnlyAdapter, CF_DATE_FORMATS (dd/MM/yyyy)
  actions/              ScreenActionRegistry, keyboard dispatcher
  editors/              built-in editors (text, number, date, datetime, select, …)
  form/                 cf-form
  grid/                 cf-grid
  templates/            cf-master-screen (later: cf-document-screen, cf-report-screen)
```

The app keeps `src/app/cf-ui.providers.ts` (wires tokens to MessageService/ClientLogService and registers domain editors) and `src/app/features/**`.
ESLint forbids `projects/cf-ui` from importing `src/app`.

---

## 2. Field definition

```ts
export type Mode = 'Add' | 'Edit' | 'Copy' | 'Detail';
export type Access = 'edit' | 'read' | 'hidden';          // ordered: hidden < read < edit

/** Built-ins plus any type the app registers. `(string & {})` keeps autocomplete for the
 *  built-in names while still allowing custom strings such as 'weight' or 'gstin'. */
export type FieldType =
  | 'text' | 'textarea' | 'number' | 'date' | 'datetime' | 'time'
  | 'select' | 'multiselect' | 'radio' | 'checkbox' | 'lookup'
  | (string & {});

export interface FieldDef {
  name: string;                  // property name in the data object
  label: string;                 // text key → CF_TEXT_RESOLVER
  type: FieldType;
  storage?: 'text' | 'number' | 'date' | 'datetime' | 'time' | 'boolean' | 'array';
                                 // only for custom types: which built-in rules apply (e.g. weight → 'number')

  key?: 'primary' | 'auto';      // primary: user-entered, locked after create; auto: server-generated
  access?: Access;               // default 'edit'
  modes?: Partial<Record<Mode, Access>>;   // cap per mode, e.g. { Edit: 'read' } = "can't change after create"
  required?: boolean;
  rules?: Rule[];

  maxLength?: number;
  min?: number;
  max?: number;
  precision?: number;            // NUMERIC(p, s)
  scale?: number;
  validators?: string[];         // named validators from the registry, e.g. ['gstin']

  options?: Option[] | { source: string; params?: Record<string, string> };  // static, or a named async source
  formula?: string;              // e.g. 'round(netWt * touch / 100, 3)'
  lookup?: LookupDef;            // used when type === 'lookup' (section 6b)

  defaults?: { add?: unknown; copy?: 'keep' | 'clear' | { value: unknown } };   // copy default: 'keep'
  secret?: boolean;              // password-style with reveal toggle
  align?: 'start' | 'center' | 'end';
  placeholder?: string;
  hint?: string;
  serverName?: string;           // server field name, for mapping INLINE messages (e.g. 'gross_wt')
  props?: Record<string, unknown>;   // free settings for custom editors (scale port, barcode prefix…)
}

export interface Option { code: string | number | boolean; label: string }

/** Declarative only: says WHICH server-registered lookup to use, never what table/SQL to query. */
export interface LookupDef {
  id: string;                    // server-registered lookup id, e.g. 'party.customer', 'item.tag'
  valueField: string;            // lookup row field stored in this field, e.g. 'id'
  displayField: string;          // lookup row field shown in the input, e.g. 'name'
  codeField?: string;            // exact-match fast path on Enter: code / phone / tag no / barcode
  map?: Record<string, string>;  // other target field ← lookup row field (e.g. { stateCode: 'stateCode' })
  params?: Record<string, string>;  // server param ← current value of a field (dependent lookups)
  minChars?: number;             // default 1
}

/** Rules live on the TARGET field: "gstin is required when partyType is B2B". */
export interface Rule {
  when: Condition;
  then: { access?: Access; required?: boolean };
}
export type Condition =
  | { field: string; in?: unknown[]; notIn?: unknown[]; empty?: boolean }
  | { all: Condition[] }
  | { any: Condition[] };

export interface EntityDef {
  name: string;                  // 'party', 'saleLine'
  fields: FieldDef[];
  rowKey: string;                // 'id'
  rowVersion?: string;           // 'updatedAt': sent back unchanged for concurrency
}
```

### Field state: one function, documented precedence

```ts
export interface FieldState {
  access: Access;
  visible: boolean;              // access !== 'hidden'
  editable: boolean;             // access === 'edit'
  required: boolean;
  reason: LockReason | null;     // why not editable: for tooltips and AI refusals
}
export type LockReason = 'detailMode' | 'autoKey' | 'primaryKey' | 'modeCap' | 'rule' | 'access';
```

`access = min(ruleAccess ?? def.access ?? 'edit', def.modes?.[mode] ?? 'edit', structuralCap)` where

- **rules decide**: if any rule fires, the most restrictive fired access wins (so `access: 'hidden'` + a rule `then: { access: 'edit' }` reveals a field conditionally)
- **modes and structure cap**: nothing can exceed them
  - `Detail` → at most `read`
  - `key: 'auto'` in Add/Copy → `read`, never required
  - `key` (either kind) in Edit → `read`
- `required` = visible AND mode ≠ Detail AND not auto-key-in-Add/Copy AND (def.required OR any fired rule says required)

Grids use the same function, with one extra cap: a grid column is editable only if `GridColumnDef.editable` is true **and** the grid is editable **and** mode ≠ Detail. A primary key is editable only on new rows.

---

## 3. Surfaces reference fields by name

### Form layout

```ts
export interface FormLayout {
  columns?: number;              // section columns side by side (default 1)
  sections: FormSection[];
}
export interface FormSection {
  title?: string;
  span?: number;                 // how many layout columns this section takes
  columns?: number;              // field grid columns inside the section (default 3)
  fields: (string | { name: string; span?: number; newRow?: boolean })[];
}
```
CSS grid with container queries collapses columns on narrow screens. **Enter order = section order, then field order**, the same as DOM and visual order, so no separate focus-order logic is needed.

### Grid

```ts
export interface GridDef {
  entity: EntityDef;
  columns: GridColumnDef[];
  editable?: boolean;
  allowAdd?: boolean;            // default true when editable
  allowDelete?: boolean;         // default true when editable
  selection?: 'none' | 'single' | 'multiple';
  data?: 'client' | 'server';    // server: sort/filter/page sent as GridQuery
  paging?: { sizes: number[] } | false;
  rowActions?: string[];         // ScreenAction ids shown per row (view/edit/delete…)
  showRowNumbers?: boolean;
  totals?: boolean;              // sticky summary footer
}
export interface GridColumnDef {
  field: string;
  width?: number;
  frozen?: 'start' | 'end';
  sortable?: boolean;
  filterable?: boolean;
  editable?: boolean;            // opt-in per column
  summary?: 'sum' | 'avg' | 'weightedAvg' | 'min' | 'max' | 'count';
  summaryWeight?: string;        // weightedAvg: Σ(v × w) / Σw, e.g. purity weighted by netWt
}

/** One serializable query object for client and server mode alike (also AI-usable). */
export interface GridQuery {
  sort: { field: string; dir: 'asc' | 'desc' }[];
  filters: Record<string, ColumnFilter>;
  match: 'all' | 'any';
  page: { index: number; size: number } | null;
}
export interface ColumnFilter {
  op: 'contains' | 'startsWith' | 'endsWith' | 'eq' | 'ne' | 'gt' | 'lt' | 'between' | 'in' | 'empty';
  value?: unknown;
  value2?: unknown;
}
```

---

## 4. Engine (from step 1, migrated to this model)

Keep: `Decimal` (exact, half away from zero), `formula` + `calculation-graph` (safe parser, topological order, cycle detection), the single write path `setFields(patch, source)` with `InputSource = 'user' | 'ai' | 'scale' | 'barcode' | 'lookup' | 'system'`, `describe()`, server-message mapping, row-key–based `GridChangeTracker` → `SaveObj<T>`.

Changes:
- `field-state.ts` implements section 2 (rules on the target field, modes as caps).
- Validation uses `min/max/precision/scale/maxLength`, the declared `storage` for custom types, and named validators from the registry.
- Defaults/Copy use `defaults.add` / `defaults.copy`; auto keys are always cleared on Copy, and so is `rowVersion`.
- No `onChangeCallback` in metadata. Screens subscribe with `engine.onChange(field, handler)` (returns an unsubscribe function), so definitions stay pure JSON.
- `engine.confirm(field)` sets a field's source to `'user'` (clears the AI/scale marker).
- `FormEngine` takes `mode` as an input signal. **The screen owns mode**; the engine never changes it.

---

## 5. Registries (how you extend without editing the library)

```ts
// app: cf-ui.providers.ts
provideCfEditors({
  weight: () => import('./editors/weight-editor').then(m => m.WeightEditor),   // lazy
  huid:   () => import('./editors/huid-editor').then(m => m.HuidEditor),
});
provideCfFormatters({ weight: (v, def) => formatNumber(v, def.scale ?? 3) });
provideCfValidators({ gstin: v => GSTIN_RE.test(String(v)) ? null : { code: 'GSTIN_INVALID' } });
provideCfOptionSources({ purities: (params) => api.purities() });
provideCfLookupSource(AppLookupSource);   // the app's common lookup endpoint (section 6b)
// No data-source registry: loading and saving are written in screen templates, not components.
```

**Editor contract.** Built-in editors are registered the same way, so custom ones get no special treatment.

```ts
export interface CfFieldContext {
  def: FieldDef;
  value: Signal<unknown>;
  state: Signal<FieldState>;
  error: Signal<string | null>;   // already resolved to text
  source: Signal<InputSource | null>;
  row: Signal<Record<string, unknown>>;   // the whole value: lookup params and display text come from other fields
  set(value: unknown, source?: InputSource): WriteResult;
  setMany(patch: Record<string, unknown>, source?: InputSource): WriteResult;   // lookups fill several fields at once
  setError(error: ValidationError | null): void;   // an error only the editor knows (LOOKUP_NOT_FOUND); blocks submit()
  labelOf(field: string): string;          // resolved label of another field ("Select Metal first")
  touch(): void;
  next(direction?: 1 | -1): void; // Enter / Shift+Enter (past the last field the host emits exitEnd)
}
// an editor component has exactly one input: ctx = input.required<CfFieldContext>()
// formatters get the row too: (value, def, row?) => string, so a lookup shows its display text in Detail mode
```

`provideCfBuiltIns()` (from `@cf/ui/editors`) registers the built-in editors, formatters and the DateOnlyAdapter; call it first so the app can override a built-in. Built-in editors load lazily (one chunk each); cf-form renders only once all of a form's editors are loaded, so fields never pop in one by one. An editor that needs Enter for itself (cf-lookup with unresolved text) marks its input `data-cf-own-enter`; cf-form then leaves that Enter alone.

**Optional template-side contract.** Components never see it. A template *may* take one as an input so the same master template works for every entity:

```ts
export interface CfDataSource<T> {
  list(query: GridQuery): Promise<{ rows: T[]; total: number }>;
  get(key: unknown): Promise<T>;
  save(changes: SaveObj<T>): Promise<SaveOutcome>;
}
export interface SaveOutcome {
  ok: boolean;
  messages: FieldMessage[];       // the template passes these down as `messages` / `serverErrors`
  insertedKeys?: unknown[];
  rowVersions?: Record<string, string>;   // key → new rowVersion (string, never a Date)
}
```

---

## 6. Components

### cf-form
- **In (inputs):** `layout`, `entity`, `mode`, `initial`, `messages` (server messages for this form, already picked out by the parent).
- **Out:** `value = model()` (two-way data), `changed({ field, value, source })`, `exitEnd` / `exitStart` (Enter pressed past the last field, Shift+Enter before the first).
- **Public surface (read via `viewChild`):** signals `valid`, `dirty`, `errors`, `modified`, `value`; methods `set(patch, source)`, `submit()` (reveals errors, returns valid), `focusFirst()`, `focusLast()`, `focusField(name)`, `focusFirstError()`, `describe()`. Typed as `CfFormApi` (`core/models/screen.ts`); every part shares `CfPart` = `valid`, `dirty`, `errors`, `describe()`, `submit()`, `focusFirst()`, `focusLast()`.
- cf-form knows nothing about lookups: `'lookup'` is just another registered editor (section 6b).
- Renders sections → fields through the editor registry (`NgComponentOutlet` with `ngComponentOutletInputs`). In Detail mode it renders formatted text through the formatter registry.

### cf-grid
- **In:** `def`, `mode`, `rows`, `loading`, `total` (server mode), `serverErrors` (keyed by cellKey, already mapped by the parent).
- **Out:** `query = model<GridQuery>()`, `selected = model()`, `rowActivated`, `rowAction({ action, row })`, `exitEnd` / `exitStart`.
- **Editable grids:** the grid owns a `GridChangeTracker` internally, loaded from `rows`. Public surface (`CfGridApi`): `saveObj()`, `valid`, `dirty`, `cellErrors`, `rows` (current), `acceptSaved(freshRows)`, `setCell(key, field, value, source)`, `keyOf(row)` (row key of a saveObj row, for message routing), `focusFirst()`, `describe()`.
- The grid never loads data. In server mode it only changes `query`; the parent fetches and passes new `rows` + `total`.
- Read cells = formatter text only. **One active cell editor at a time** (Excel style): arrows/Tab move, Enter or typing starts editing, Enter commits and moves down, Esc cancels. Ctrl+Insert adds a row, Ctrl+Delete deletes one, Ctrl+Z restores the last deleted row.
- Sticky header, row numbers, selection, `frozen` columns, row-action column, sticky totals footer.
- Client mode: sort/filter/page computed locally from `query`. Server mode: emits `query` changes only.

### Templates (built from real screens, not in advance)
Templates are the **containers**: they own mode, data loading, saving, actions and everything that spans parts. Components are the **presenters**.
- `cf-master-screen`: list grid + filter + form with Add/Edit/Copy/Detail. **Owns mode and actions**: New, Edit, Copy, Save, Save & New, Delete, Cancel. Build it with the first real master (Party).
- `cf-document-screen`: header form + lines grid + totals (bills, issue/receipt). Build it with the first real transaction (Sales bill).
- `cf-report-screen`: filter + grid + export. Build it when the first report is needed.

**Mode transitions.** A screen changes `mode` and `initial` together. Save & New → Add with defaults. Save & Stay → Edit with the saved row, including the new key and rowVersion from `SaveOutcome`.

---

## 6a. Screen composition (several forms + grids on one screen)

Components stay independent and never know about each other. **The template that hosts them does all the coordination**, reading each part through `viewChild` and its public surface (section 6).

To avoid writing the same coordination in every template, the library ships an optional plain helper class, `CfScreenParts`. It works like `FormEngine`: the **template** creates it and hands it its parts. Components never inject it.

```ts
// inside a template component
private header = viewChild.required(CfForm);
private lines  = viewChild.required(CfGrid);
protected parts = new CfScreenParts({ header: this.header, lines: this.lines });
// parts.valid(), parts.dirty(), parts.errors(), parts.describe(), parts.saveObj(), parts.submitAll(),
// parts.routeMessages(messages) → { parts: { header: [...], lines: [...] }, screen: [...] },
// parts.focusNext(current) / focusPrev(current) / focusPart(n) / focusFirstInvalid()
// Parts are read lazily (only in computed()/methods), so creating it in a field initializer is safe.
```

What the template (with or without the helper) is responsible for:
- **Mode:** one `mode` signal, passed to every part.
- **One state for the screen:** combined `dirty` / `valid` / errors for one error summary, plus one unsaved-changes guard (`canDeactivate`).
- **Saving:** collect `{ header: …, lines: grid.saveObj() }` and send it to ONE endpoint per document. The backend saves all parts inside `TransactionRunner`, so a bill can never be half-saved. After success: `grid.acceptSaved(fresh)` and a new `initial` for the form.
- **Routing server messages:** INLINE `field` uses `header.grossWt`, `lines.add[2].fineWt` or `lines.update[0].rate`. The index is the position in that part's SaveObj list; the template maps it back to the row key and passes each part only its own messages. No temp keys leak into DTOs.
- **Cross-part calculations:**
  - totals: a `computed()` over `grid.rows()` (e.g. Σ fineWt), pushed into the header with `form.set({ totalFineWt }, 'system')`
  - header values a line formula needs (e.g. `rate`): passed into the grid as a `context` input that formulas read with a `ctx_` prefix (`netWt * ctx_rate`). Changing it recomputes every row (`GridChangeTracker` option `context` + `setContext()`; recomputed cells are tagged `'system'`). `ctx_` refs are only allowed where a context exists; in a FormEngine they stay an "unknown field" error, so typos are loud.
- **Focus between parts:** on a part's `exitEnd`, call the next part's `focusFirst()` (header → first line cell → totals/payment). F6 / Shift+F6 and Alt+1…9 are ScreenActions registered by the template.
- **UX rules for counter screens:**
  - one primary work area per screen (the lines grid for documents)
  - header ≤ 2 rows of fields
  - secondary details in collapsible sections or tabs, not more side-by-side forms
  - sticky totals at the bottom
  - one error summary at the top, listing errors from all parts; Enter on an item jumps to the field

## 6b. Lookup (`cf-lookup`, a standalone component)

One component used three ways: as the registered `'lookup'` editor in cf-form, as the active cell editor in cf-grid, and on its own (e.g. a search box in a toolbar).
All behaviour lives here. Forms and grids just render an editor.

**Interaction (fastest path first):**
1. **Exact code + Enter** (`codeField`): a party code, phone number, tag number or barcode scan resolves directly, fills the field and moves on. No list opens.
2. **Type-ahead**: a debounced dropdown of the top ~10 matches; arrows + Enter pick one.
3. **F2 / search icon**: a full lookup dialog with a cf-grid, filters and paging for advanced search.
- Selecting writes `valueField` → field, plus every `map` entry, through the host's write path (`ctx.setMany(patch, 'lookup')`), in one call.
- Editing the text after a selection clears the value AND every mapped field, so a stale party id can never stay behind a changed name.
- On blur, unresolved text is a validation error (`LOOKUP_NOT_FOUND`).
- `params` sends dependent values (e.g. `{ metalType: 'metal' }`). Every declared param counts as required: an empty one blocks the search with a hint.
- The field stores `valueField` with the field's declared `storage` (e.g. `storage: 'number'` for an id), not forced to text.
- Without a `map` entry for `displayField`, cf-lookup asks `resolve()` once for the stored value's text.

**Library ↔ app contract.** The library knows no URLs:
```ts
export interface CfLookupSource {
  search(id: string, req: {
    text: string; exact?: boolean;
    params: Record<string, unknown>;
    page: { index: number; size: number };
  }): Promise<{ rows: Record<string, unknown>[]; total: number; columns: LookupColumn[] }>;
  /** Batch: display text for stored values (Edit/Detail load, grids). One call for all rows, never N calls. */
  resolve(id: string, values: unknown[], params?: Record<string, unknown>): Promise<Record<string, unknown>[]>;
}
export interface LookupColumn { field: string; label: string; type?: FieldType; width?: number }
```

**Server side (CaratFlow): one common endpoint, `POST /api/lookup/{id}`, backed by a server-side registry.**
- Each lookup id is registered in C# (or a lookup table): source view/table, returned columns, search columns, code column, allowed params, required permission. The client sends only `id`, text, params and paging, **never table/column names or SQL**. Otherwise anyone could query `core.users.password_hash`.
- Branch / fiscal-year isolation, `is_active` filtering and role permissions are applied server-side on every lookup.
- Searches are limited (default 20) and indexed: `pg_trgm` GIN indexes for "contains" on names, b-tree for codes/phones.
- Small static lists (purities, units, tax rules) are better as `options: { source }` with client caching than as lookups.
- Records loaded for Edit should already include display text (e.g. `partyId` + `partyName`). `resolve` is the fallback, not the default.

---

## 7. Default keymap (override with CF_KEYMAP)

| Key | Action |
|---|---|
| Enter / Shift+Enter | next / previous field (on a closed select: advance; Alt+↓ opens) |
| F2 | open the full lookup dialog for the focused lookup field |
| F6 / Shift+F6 | next / previous screen part (header, lines, totals…) · `CfKeymap.nextPart` / `prevPart` |
| Alt+1…9 | jump to screen part n · `CfKeymap.parts[n-1]` |
| Ctrl+S / F10 | save |
| Esc | cancel edit / close |
| Ctrl+Insert / Ctrl+Delete | add / delete grid row |
| Ctrl+Z | undo last grid delete |

---

## 8. Theming

CSS custom properties only: `--cf-dirty-bg`, `--cf-ai-marker`, `--cf-error`, `--cf-row-height`, `--cf-cell-padding`. Another ERP themes the kit without touching it.
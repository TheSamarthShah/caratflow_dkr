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
  templates/            cf-screen-host, cf-master-screen, cf-report-screen, screen-config validator,
                        draft store, unsaved-changes guard. No document template: see section 6.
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
  align?: 'start' | 'center' | 'end';   // else numbers right; a lookup or option shows a name, so left even when it stores a number
  prefix?: string;               // text key shown before the value in a form ('₹'); never stored, grids put units in the header
  suffix?: string;               // text key shown after the value in a form ('g', '%')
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
  textField?: string;            // field in THIS record that holds the display text (e.g. 'partyName'),
                                 // so grids and Detail mode show a name without calling resolve()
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
  rowVersion?: string;           // name of the row-version field, e.g. 'rowVersion' (an integer the
                                 // server's audit trigger increments); sent back unchanged for concurrency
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
// cf-form / cf-grid see no data source: loading and saving are written in screen templates.
// The JSON templates (section 6, Templates) look theirs up by name in @cf/ui/templates registries.
```

**Editor contract.** Built-in editors are registered the same way, so custom ones get no special treatment.

```ts
export interface CfFieldContext {
  def: FieldDef;
  value: Signal<unknown>;
  state: Signal<FieldState>;
  error: Signal<string | null>;   // already resolved to text
  source: Signal<InputSource | null>;
  set(value: unknown, source?: InputSource): WriteResult;
  setMany(patch: Record<string, unknown>, source?: InputSource): WriteResult;   // lookups fill several fields at once
  touch(): void;
  next(direction?: 1 | -1): void; // Enter / Shift+Enter (past the last field the host emits exitEnd)
  variant: 'form' | 'cell';       // 'cell' = compact, no label/hint, Enter commits instead of moving focus
  cancel(): void;                 // cell only: Esc restores the value from when editing started
  ids?: { input: string; label: string; message: string };   // form only: put `input` on the main control, aria-describedby → `message`
  marker?: Signal<'ai' | 'scale' | 'barcode' | null>;      // machine-filled value no person has confirmed yet
  confirm?(): void;               // a person accepts it (the cf-confirm-chip calls this)
  start?: { key: string; text: string }; // cell only: the key that opened the editor + every printable key typed
                                  // before it was ready (a scan burst). Start with `text` instead of the value.
  pending: Signal<string>;        // uncommitted text the editor reported through claim() ('' = none)
  flush(): Promise<boolean>;      // host: commit the pending text now, without moving (Tab, Enter queued by a scan)
  claim(hooks: { pending?: Signal<string>; flush?: () => boolean | Promise<boolean> }): void; // editor, once
}
// Hosts build pending/flush/claim with createEditorHooks().
// No host ever replays keys into an editor (no synthetic KeyboardEvents) and none reads editor state from the DOM:
// the opening key arrives as `start`, unresolved text as `pending`. While pending is non-empty, cf-form leaves
// Enter to the editor and cf-grid's submit() returns false; cf-grid's Tab (and a queued Enter) flush first.
// an editor component has exactly one input: ctx = input.required<CfFieldContext>()
```

**Editor markup (docs/design-system Field, NumberField, Lookup).** No `mat-form-field`. The host draws the frame, the editor only its control:
- `variant: 'form'`: a `.cf-input` box (`cf-input--num` for numbers) holding a plain `<input>`, affixes from `prefix`/`suffix`, `<cf-confirm-chip [ctx]>` and any suffix `cf-btn--icon` (search, calendar, reveal). cf-form draws the label above, the state classes and the hint/error line.
- `variant: 'cell'`: a `.cf-cell-editor` wrapper holding a bare `cf-cell-input` (no affixes, no buttons), so the editor fits its row height exactly. A lookup's list still opens below the cell; a date opens its popup with Alt+↓.
- Material stays only for the popups: `mat-select` sits bare in the box (its option panel), `matDatepicker` on the plain input (its calendar). Radio is a `cf-seg` and checkbox a `cf-check`, both over visually hidden native inputs.

**Optional template-side contract.** Components never see it. A template *may* take one as an input so the same master template works for every entity:

```ts
export interface CfDataSource<T> {
  list(query: GridQuery): Promise<{ rows: T[]; total: number }>;
  get(key: unknown): Promise<T>;
  save(changes: SaveObj<T>): Promise<SaveOutcome>;
  describeError?(error: unknown): string | null;   // words for a failed list/get (a refusal says so)
}
export interface SaveOutcome {
  ok: boolean;
  messages: FieldMessage[];       // the template passes these down as `messages` / `serverErrors`
  insertedKeys?: unknown[];
  rowVersions?: Record<string, number>;   // key → new integer rowVersion
}
```

---

## 6. Components

### cf-form
- **In (inputs):** `layout`, `entity`, `mode`, `initial`, `messages` (server messages for this form, already picked out by the parent).
- **Out:** `value = model()` (two-way data), `changed({ field, value, source })`, `exitEnd` / `exitStart` (Enter pressed past the last field, Shift+Enter before the first).
- **Public surface (read via `viewChild`):** signals `valid`, `dirty`, `errors`, `modified`; methods `set(patch, source)`, `submit()` (reveals errors, returns valid), `focusFirst()`, `focusLast()`, `focusField(name)`, `describe()`.
- cf-form knows nothing about lookups: `'lookup'` is just another registered editor (section 6b).
- Renders sections → fields through the editor registry (`NgComponentOutlet` with `ngComponentOutletInputs`). In Detail mode it renders formatted text through the formatter registry, in the read-only look.
- Draws each field's frame: `cf-field` with the label above (`cf-req` asterisk when required, `for` = the editor's input), the editor, then ONE line: the error (`cf-field__msg`, only after touch or submit), else "Changed from …" (Edit mode, old value through the formatter), else the hint. State classes on `cf-field`: `--readonly` (not editable, including Detail), `--dirty`, `--error`, `--machine`.
- Enter on a machine-filled field confirms the value (`engine.confirm`) before moving on; clicking the `cf-confirm` chip does the same.
- **Focus before the editors load.** Editors are lazy chunks and the form draws no field until all of them have loaded, so on a fresh screen `focusFirst()` / `focusLast()` / `focusField()` / `focusFirstError()` usually run while there is nothing to focus. The form then keeps the WISH (not a field) and returns `true` ("will do"; `false` only when no field could take it). It carries the wish out right after the fields are drawn, working out the target then, because mode, values and errors may have changed. If that field's editor failed to load, the next field in Enter order gets the cursor. A newer request replaces the wish. A `pointerdown` anywhere drops it, and so does focus that has moved elsewhere by then. A key pressed while the focus is on `body` does not drop it (an impatient user on a slow PC still gets the cursor). Templates therefore call `focusFirst()` once and never retry it with a timeout.
- A field the FORM focused (any `focus*()` call) and the user has not worked in (no key, no click inside it, no new value) is not touched when it loses the focus: leaving it by mouse shows no red "required".

### cf-grid
`@cf/ui/grid` implements `CfGridApi`. Selection is an array of row keys. Replace changed row objects to invalidate cached display text. A lookup uses `textField` or the existing `map` target fed by `displayField`.

Draft rows participate in live calculations. They enter the public rows, validation and save payload on the first non-empty commit. Escape restores the editor's writes, including mapped lookup targets and source markers. While editing, the visible order stays fixed so sorting and filtering cannot remove an active editor. Keyboard undo restores unsaved edits and temporary keys. The delete payload always carries the original server row version.

In read-only navigation Enter activates the row. In a column header Enter cycles the sort direction (Shift preserves other columns) and Alt+Down opens the filter, where Tab moves between its fields, Enter applies and Escape closes. A text column can be filtered with "between" too, both ends included and case ignored: for running numbers such as RG00041 to RG00500. Home/End move within the row and PageUp/PageDown move by a viewport within the loaded page. The paginator is a separate control; its captions come from the texts (`CF_GRID_PER_PAGE`, `CF_GRID_NEXT_PAGE`, `CF_GRID_PREV_PAGE`, `CF_GRID_FIRST_PAGE`, `CF_GRID_LAST_PAGE`, `CF_GRID_RANGE`, `CF_GRID_RANGE_EMPTY`) through `CfPaginatorIntl`, which cf-grid provides; Material's English stays for a code the texts don't know.

Client summaries use the filtered set. The optional server `totals` input is a field-to-value record of decimal strings, numbers or nulls. A zero denominator displays a blank. Numeric summaries default to two places when the field has no scale. Counts are whole numbers.

- **In:** `def`, `mode`, `rows`, `label` (text key of the table's aria-label; the entity's name when absent), `loading`, `total` (server mode), `serverErrors` (keyed by cellKey, already mapped by the parent; the grid shows each one only while its cell still holds the value it had when the errors arrived, so editing the cell clears it), `context` (values from other parts that formulas read as `ctx_*`).
- **Out:** `query = model<GridQuery>()`, `selected = model()`, `rowActivated`, `rowAction({ action, row })`, `exitEnd` / `exitStart`.
- **Editable grids:** the grid owns a `GridChangeTracker` internally, loaded from `rows`. Public surface: `saveObj()`, `valid`, `dirty`, `cellErrors`, `rows` (current), `acceptSaved(freshRows)`, `setCell(key, field, value, source)`, `addRow(patch, source)`, `deleteRow(key)`, `focusFirst()`, `focusFirstError()` (after a failed `submit()`: the first cell that shows an error, in Enter order; false when none), `describe()`.
- **Rows the screen adds:** `allowAdd: false` means the user can't add rows (no trailing blank row, no Ctrl+Insert). The screen still can, with `addRow(patch, 'system')`, e.g. a line for a scanned barcode; any other source is refused. `deleteRow(key)` removes a row exactly as Ctrl+Delete does (Ctrl+Z undoes it).
- The grid never loads data. In server mode it only changes `query`; the parent fetches and passes new `rows` + `total`.
- Read cells = formatter text only (formatted once per row object, cached in a WeakMap, so a re-render doesn't re-format 500 rows). **One active cell editor at a time**, built from the same editor registry with `variant: 'cell'`.
- `rows` input: a NEW array reference reloads the grid (discarding edits). So do a new `mode` and a `def` with a different STRUCTURE (row key, column names, `editable`, `allowAdd`). A new `def` object with the same structure keeps all edits; its rules and formulas apply live. After a save, templates call `acceptSaved(fresh)` instead. A template must never feed `grid.rows()` back into the `rows` input.
- Sticky header, row numbers, selection (by row key), `frozen` columns, row-action column, sticky totals footer.
- Looks (docs/design-system DataGrid): the table carries `.cf-table` inside a `.cf-grid` frame; mat-table's `--mat-table-*` tokens are pointed at ours (32px rows, our fonts and lines). Cell classes: `cf-num` (numeric), `cf-col--calc` (a cell of an editable grid you can't type into: sunken, semibold), `cf-col--rownum`, and the states `is-dirty`, `is-machine`, `is-error` (ring + corner flag, reason in the tooltip), `is-active` (the current cell, only while focus is in the grid) and `is-editing`. Rows: `cf-row--selected`, `cf-row--draft`. Sort shows `arrow_upward`/`arrow_downward` (plus a rank with several keys); the filter icon shows on hover and stays primary while a filter is active.
- The cell editor is the registry editor with `variant: 'cell'` (a bare `cf-cell-input`, `width: 0; min-width: 100%`), in a cell with no padding: starting an edit never changes the row height or a column width.
- Client mode: sort/filter/page computed locally from `query`. Server mode: emits `query` changes only.
- Totals use `Decimal` over the **filtered** rows (not just the current page), rounded to each column's scale. `weightedAvg` = Σ(v × w) / Σw.
- Mode `Detail` or `editable: false` → no editors at all.

**Grid keyboard (ARIA grid pattern: the grid is ONE tab stop, arrows move inside it).**

| Key | Navigating | Editing a cell |
|---|---|---|
| Arrows | move active cell | move caret inside the editor |
| Enter | start editing | commit, then move right to the next editable cell; after the last one in a row, go to the next row's first editable cell |
| Typing a character | start editing, replacing the content (Excel): the key and any keys typed before the editor is ready (a barcode scan) reach it as `ctx.start`; an Enter in that burst commits once it is ready (a lookup resolves first) | n/a |
| F2 | open lookup (lookup cells) / start editing (other cells) | lookup: open dialog |
| Esc | n/a | cancel and restore the original value |
| Tab / Shift+Tab | leave the grid (exitEnd / exitStart) | commit, move to next / previous editable cell |
| Ctrl+Insert | add a row below and start editing its first editable cell | |
| Ctrl+Delete | delete the row (no confirm; a toast says "Ctrl+Z to undo") | |
| Ctrl+Z | restore the last deleted row | native undo inside the editor |
| Space | toggle row selection (selection mode) | |

**Document line entry:** when `allowAdd` is on, there's always one trailing blank row. Committing anything in it makes it a real row and adds a new blank row below. Enter on the first cell of a still-blank trailing row emits `exitEnd` (header → lines → totals/payment). Blank rows are never part of `saveObj()`.

### Shell and feedback (presentational, `@cf/ui/shell`, `@cf/ui/feedback`)
Inputs, outputs and content slots only; they never call services. Domain things (branch, fiscal year, rates, user) are projected by the app.
- `cf-app-shell`: `brand` (text key), `railItems: CfRailItem[]` (`{ id, icon, label }`, icon-only buttons with tooltip and aria-label), `activeItem = model()`. Slots: `[cfShellContext]` (after the brand), `[cfShellEnd]` (right of the top bar), default content (the screen area, which scrolls), `[cfShellStatus]` (the status bar row).
- `cf-status-bar`: `keys: CfKeyHint[]` (built with `keyHints(registry.actions(), ids)` from `@cf/ui/actions`, never by hand; at most `max` = 6), `status: string[]` (resolved texts on the right).
- `cf-banner`: `kind` ('error' → role alert, 'info' → role status), `icon`, `heading` (resolved text); body by content, buttons in `[cfBannerActions]`.
- `cf-error-summary`: `errors: { label, text, context? }[]` (CfPartError / CfScreenError fit), `messages: string[]` (screen-level), `heading` (text key, gets `{ count }`); each item is a button and emits `jump(item)`: the template moves focus. Renders nothing when there is nothing to show; the template decides when (after a save attempt).

### Templates (built from real screens, not in advance)
Templates are the **containers**: they own mode, data loading, saving, actions and everything that spans parts. Components are the **presenters**.
JSON-configured templates cover masters, lists and reports only (D12). They live in `@cf/ui/templates`:
- `cf-master-screen`: list grid (server mode) + form with Add/Edit/Copy/Detail. **Owns mode and actions**: New, Edit, Copy, Save, Save & New, Cancel. There is no Delete: masters are deactivated through their `isActive` field. `addOnly` configs (daily rates) open saved rows in Detail and offer only New/Save/Save & New/Cancel; after any Save they start the next new record with the cursor on its first field. A list or record that can't be loaded says why in a banner of its own (`describeError`, else CF_LOAD_FAILED), never in the save summary.
- `cf-report-screen`: filter form + read-only grid + server totals. Run = Ctrl+Enter. Export comes later.
- `cf-screen-host`: the route component (`/s/:screenId`). Loads the config by id, validates it, renders the right template.

**Screen configs** (`@cf/ui/core` models, plain JSON, no functions; see `screen-config.ts`):
```ts
interface MasterScreenConfig {
  kind: 'master'; id: string; title: string;
  entity: string;                 // name in provideCfEntities
  dataSource: string;             // name in provideCfDataSources (a CfDataSource)
  list: { columns: GridColumnDef[]; pageSizes?: number[]; defaultSort?: GridQuery['sort']; defaultFilters?: GridQuery['filters'] };
  form: FormLayout;
  actions?: MasterActionId[];     // default: all that apply
  commands?: { id: string; label: string; command: string; shortcut?: string }[]; // extra actions on the open record
  addOnly?: boolean;
  draft?: boolean;                // browser draft of unsaved edits (default true)
}
interface ReportScreenConfig {
  kind: 'report'; id: string; title: string;
  filterEntity: string; filters: FormLayout;
  entity: string; columns: GridColumnDef[];
  dataSource: string;             // name in provideCfReportSources (a CfReportSource)
  pageSizes?: number[]; autoRun?: boolean;
}
```
Registries (`@cf/ui/templates`): `provideCfEntities`, `provideCfScreens` (id → lazy loader of the JSON), `provideCfDataSources`, `provideCfReportSources`, `provideCfMasterCommands` (name → lazy loader of the class, `() => import('./x').then((m) => m.X)`). A data source is the app's class around its API; the template calls it, components never see it. `resolveScreen` downloads and creates the classes a screen names (`CfTemplateRegistry.prepare`) before the screen renders, so the getters stay synchronous; each class gets one instance, created in a child of the root injector (it may inject root services, but not another lazy class: share state through a root service). A failed download is tried again on the next open. Lazy, because a class drags in what it imports (a command's dialog, MatDialog) and the registries are app-wide.
**Master commands.** A master config may list `commands`: screen-specific actions on the open record (e.g. "Reset password" on staff users), shown after the built-in actions and registered as ScreenActions (with their `shortcut`). The config only names the handler (`command`); the app registers a class implementing `CfMasterCommand.run({ screenId, recordKey, record })` with `provideCfMasterCommands`. Like a data source it may call the app's API, and it may open its own dialog. A command is enabled only for a saved record (Edit/Detail) with no unsaved edits, since it acts on what is stored. It resolves to `{ reload: true }` when it changed the record (the template then reads the record and the list again); a thrown error shows `CF_COMMAND_FAILED`. Command ids must not clash with built-in action ids.
A `CfReportSource.run(filters, query)` resolves to `{ rows, total, totals? }` (totals are computed by the server over ALL matching rows, field → value), or to `{ ok: false, messages }` when the server refuses the filters (a 422): like a failed save, INLINE messages go under their filter field and the rest to the error summary. It throws only for real failures (offline, 500), which show `CF_LOAD_FAILED`.
`validateScreenConfig(config, registries)` checks that the entity, data source, command handlers and every referenced field exist and the action ids are known; the host runs it on load (the configs will come from the DB) and a spec runs it over every config file. `screen-config.schema.json` gives editors autocomplete via `"$schema"`.

**Access policy (`CF_SCREEN_ACCESS`).** The app may provide `(screenId) => CfScreenAccess` (`{ actions?: MasterActionId[]; commands?: string[]; fields?: Record<field, Access> }`), e.g. from the signed-in user's permissions. It only narrows: the master screen intersects `actions` (and `commands`, by id) with the config's (toolbar and shortcuts alike, through `enabled`), and `capEntityAccess` folds each field cap into that field's `modes` caps before the entity reaches cf-form. Mode caps always apply in the field-state precedence, so a rule's `then.access` cannot lift a permission cap, and field state still comes only from `resolveFieldState`. Without `save` and `saveNew` every field is capped at `read`. The policy function is called inside a `computed`, so a change of user or role re-applies it. It is a convenience: the server must refuse the same actions itself.

**Unsaved changes.** The template exposes `dirty`; `cfUnsavedChangesGuard` (a functional `canDeactivate`) asks before leaving, and so does choosing another list row. While dirty, `beforeunload` warns too.
**Browser draft (masters).** `DraftStore` keeps unsaved edits in localStorage (every call in try/catch: storage may be full, blocked or hold junk). The key is `cf.draft.{scope}.{screenId}.{key|new}`, where `scope` comes from the app's `CF_DRAFT_SCOPE` token (client + user), so two cashiers sharing a counter PC never see each other's drafts. Secret fields are never stored. An Edit draft keeps the loaded `rowVersion`, so a stale draft fails with a conflict instead of overwriting newer data.

There is **no document template**. The billing counter (sales bill, purchase, issue/receipt) is a hand-built screen in the app that composes cf-form, cf-grid and `CfScreenParts` as section 6a describes. Its layout follows `docs/design-system/components/DocumentTemplate`, which stays as a layout reference only. Posted documents are append-only: the screen offers no Edit or Delete for them, only an owner-only Void with a reason; corrections are credit notes.

**Mode transitions.** A screen changes `mode` and `initial` together. Save & New → Add with defaults. Save & Stay → Edit with the saved row, including the new key and rowVersion from `SaveOutcome`.

---

## 6a. Screen composition (several forms + grids on one screen)

This applies equally to a hand-built screen such as the billing counter ("template" below means whichever screen hosts the parts).
Components stay independent and never know about each other. **The template that hosts them does all the coordination**, reading each part through `viewChild` and its public surface (section 6).

To avoid writing the same coordination in every template, the library ships an optional plain helper class, `CfScreenParts`. It works like `FormEngine`: the **template** creates it and hands it its parts. Components never inject it.

```ts
// inside a template component
private header = viewChild.required(CfForm);
private lines  = viewChild.required(CfGrid);
protected parts = new CfScreenParts({ header: this.header, lines: this.lines });
// parts.valid(), parts.dirty(), parts.errors(), parts.describe(), parts.saveObj(),
// parts.routeMessages(messages), parts.focusNext(current)
```

What the template (with or without the helper) is responsible for:
- **Mode:** one `mode` signal, passed to every part.
- **One state for the screen:** combined `dirty` / `valid` / errors for one error summary, plus one unsaved-changes guard (`canDeactivate`).
- **Saving:** collect `{ header: …, lines: grid.saveObj() }` and send it to ONE endpoint per document. The backend saves all parts inside `TransactionRunner`, so a bill can never be half-saved. After success: `grid.acceptSaved(fresh)` and a new `initial` for the form.
- **Routing server messages:** INLINE `field` uses `header.grossWt`, `lines.add[2].fineWt` or `lines.update[0].rate`. The index is the position in that part's SaveObj list; the template maps it back to the row key and passes each part only its own messages. No temp keys leak into DTOs.
- **Cross-part calculations:**
  - totals: a `computed()` over `grid.rows()` (e.g. Σ fineWt), pushed into the header with `form.set({ totalFineWt }, 'system')`
  - header values a line formula needs (e.g. `rate`): passed into the grid as a `context` input that formulas read with a `ctx_` prefix (`netWt * ctx_rate`). Changing it recomputes every row.
- **Focus between parts:** on a part's `exitEnd`, call the next part's `focusFirst()` (header → first line cell → totals/payment). F6 / Shift+F6 and Alt+1…9 are ScreenActions registered by the template.
- **Where the cursor starts:** every screen puts it somewhere when it opens. A form screen calls `focusFirst()` once (the form keeps the wish until its editors load). A list screen focuses the first row after its FIRST load only (never after a sort, filter or page change), and only if nothing else has the focus. A master opens on a new record, so the cursor starts in the form; a user who may not edit starts on the first list row instead.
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
- `params` sends dependent values (e.g. `{ metalType: 'metal' }`). An empty required param blocks the search with a hint.

**Leaving a lookup with typed text (B3e: typed text is never silently ignored).** Text that does not resolve to a pick always ends as a visible message under the field, never as a silently empty value.
- **Enter** (unchanged): the exact search first (`codeField`: code, phone), then the normal search. One row → it is picked and the cursor moves on. Several → the list opens and the cursor stays.
- **Tab** (`ctx.flush('tab')`, in cf-form and in a grid cell alike): the highlighted row is taken only if the user moved to it with the arrows, or if exactly one row matches (`total` 1). Otherwise the exact search is tried: one row → pick and move on. Several matches → the list stays open, the cursor stays in the field, `LOOKUP_CHOOSE`. A second Tab on the same unresolved text leaves the field with its message.
- **Click elsewhere** (blur to another element of the page): a background resolve (`ctx.settle()`) that never moves the focus. It picks ONLY an exact code (exact search, one row) or an exact full display text (any case) that is the single match: if `total` > the rows returned, it is not a single match. Otherwise `LOOKUP_CHOOSE`; nothing found → `LOOKUP_NOT_FOUND`.
- **Window or tab blur** (`document.hasFocus()` false): nothing happens. The text stays for when the user comes back.
- **Messages:** "Searching…" (`CF_LOOKUP_SEARCHING`) while a resolve is on its way; `LOOKUP_NOT_FOUND`; `LOOKUP_CHOOSE`; `LOOKUP_NO_ANSWER` when the search failed.
- **Late answers** are dropped when the user typed again, picked something, or the form was reset or destroyed meanwhile.
- **Save, Search and post resolve first:** a template calls `form.flush()` / `grid.flush()` or `parts.flushAll()` before it validates. `flushAll()` goes part by part (in their order), stops at the first failure and puts the cursor there with its message. It covers a lookup in an open grid cell too. Editors take part through the `flush(reason)` / `settle()` hooks of `ctx.claim()`; an editor without them always answers "go on".
- **cf-grid, focus to nowhere:** when an open cell editor blurs with a null `relatedTarget` (a click on empty space), the grid waits one task. If the focus stayed outside the table, an overlay and another session, and the window still has the focus, it settles a pending lookup and then finishes the edit: a blank last line is promoted to a row, exactly as Enter would. A failed settle leaves the editor open with its message.
- **cf-grid, Enter and then a shortcut:** after a commit the grid gives the next cell the cursor once it is drawn. If a shortcut (F8, F6) moved the cursor out of the grid meanwhile, it stays there. The same while a cell's editor is still loading: what was typed is committed, and the cursor is not taken back. `flush()` waits for such an editor, so F9 in the same moment as the last digit saves that digit.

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

## 6c. Text and translations

The library resolves every label and message key through `CF_TEXT_RESOLVER` (the `cfText` pipe) and knows nothing about where texts come from.
CaratFlow's resolver reads static JSON per language (`en`, `hi`, `gu`), generated at build time from the DB message seed, so no request is needed to show a screen. The DB keeps only texts the owner may edit and print templates.

---

## 7. Default keymap (override with CF_KEYMAP)

| Key | Action |
|---|---|
| Enter / Shift+Enter | next / previous field (on a closed select: advance; Alt+↓ opens) |
| F2 | open the full lookup dialog for the focused lookup field |
| F6 / Shift+F6 | next / previous screen part (header, lines, totals…) |
| Alt+1…9 | jump to screen part n |
| Ctrl+S / F10 | save |
| Esc | cancel edit / close |
| Ctrl+Insert / Ctrl+Delete | add / delete grid row |
| Ctrl+Z | undo last grid delete |

**Held keys (`ScreenActionRegistry`).** A key-down flagged `repeat` never runs an action. An action with `releaseFirst` (a second press that commits: post, void, closing or cancelling a stock count) also ignores a key-down of a key that is still held: the registry notes each key-down in the capture phase and forgets the key on its key-up, so repeats WITHOUT the flag (remote desktop, some USB keyboards and scanner wedges) don't count either. A key-up can get lost when the window or the tab loses the focus, so both forget every key; any other lost key-up lapses 2 s after that key's last key-down. 2 s and not 1 s: Windows waits up to about 1 s before a held key starts repeating, and the first repeat must never look like a new press. A click or `run(id)` is a deliberate action of its own and is not held back.
**Limit:** a remote desktop that sends a key-down AND a key-up for every repeat can't be told apart from real presses; there a held F9 can still confirm. The confirm panels show what will be committed, and Enter never confirms.

---

## 8. Theming

The look is defined by `docs/design-system/` (tokens, component classes, previews). The library ships it as plain SCSS in `projects/cf-ui/styles/`, which the app loads once from its global stylesheet (`@use '../projects/cf-ui/styles' as cf;`):

- `_tokens.scss`: every `--cf-*` custom property from `docs/design-system/tokens.css` (surfaces, lines, ink, primary, gold, state colours `--cf-dirty-bg` / `--cf-ai-marker` / `--cf-error`, shell, shadows, spacing, radii, `--cf-control-height` = `--cf-row-height`, `--cf-cell-pad-x/y`, `--font-sans`) plus the type classes. Keep it in step with `tokens.css`.
- One partial per design-system component, with the same class names as `components/bundle.css` (`cf-field`, `cf-input`, `cf-btn`, `cf-table`, `cf-banner`, …). The classes are global, so form editors and grid cell editors share one set of rules.
- `cf.material-bridge` (mixin): re-points Material's `--mat-sys-*` colour, shape and elevation roles at our tokens. Include it right after `mat.theme()` in the same selector. Material stays only for overlays and complex widgets (select panel, datepicker, menu, dialog, tooltip, snackbar, paginator).
- Icons: Material Symbols Outlined, self-hosted (`material-symbols` npm package, loaded by the app as a committed subset of the icons it uses: `npm run icons`; `npm test` fails when a name is missing, because a missing icon shows its name as text). Render them as `<mat-icon fontSet="material-symbols-outlined">name</mat-icon>`; inside the library always write the `fontSet` so it doesn't depend on app setup. Size modifiers `cf-icon--sm` (16px) and `cf-icon--fill`. No hand-drawn SVG paths.
- No motion: the app turns Material ripples (`MAT_RIPPLE_GLOBAL_OPTIONS`) and animations (`MATERIAL_ANIMATIONS`) off globally.

Another ERP themes the kit by overriding the `--cf-*` variables, without touching the library.

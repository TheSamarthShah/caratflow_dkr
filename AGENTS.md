# CaratFlow

ERP, inventory and bookkeeping for Indian jewellery retailers, wholesalers and manufacturers.
Backend: ASP.NET Core Web API + Dapper + PostgreSQL. Frontend: Angular 22 (standalone, zoneless) + Angular Material 22.
Users work at fast billing counters on modest hardware: speed, keyboard flow and correct gold/cash math matter more than visual polish.

## Repo layout
- `CaratFlow.Api/`: .NET API, vertical slices per business domain
  - `Common/`: shared infrastructure (BaseRepository, TransactionRunner, AppException/AppErrors, MessageService, GlobalExceptionHandler, ApiResponse)
  - `Database/Client/Scripts/`: DbUp versioned migrations for every client database (never edit an applied script; add a new numbered one). Their resource names stay `CaratFlow.Api.Database.Scripts.*` via `LogicalName` in the csproj because the journal stores them: never change those.
  - `Database/Client/Seed/`: idempotent client seeds (`ON CONFLICT DO NOTHING`), run always
  - `Database/Control/Scripts/` + `Database/Control/Seed/`: the same for the control DB `caratflow_control`
  - `Core/Clients/Cli/`: admin commands run by the API executable (`migrate control`, `migrate clients [--client CODE]`, `client create`, `client set-branch-state`, `client set-estimate-days`, `client set-cash-limit`, `client set-old-gold-limit`, `user reset-password`)
- `Ui/projects/cf-ui/`: **general-purpose** library `@cf/ui` (design: `docs/cf-ui-design.md`). It must stay CaratFlow-free: no jewellery or GST terms, no imports from `src/app` (ESLint enforces), no app services. The app plugs in through tokens.
  - `src/core/` → `@cf/ui/core`: `models/` (FieldDef, LookupDef, EntityDef, FormLayout, GridDef, GridQuery, SaveObj, FieldMessage, `screen.ts`: CfPart / CfFormApi / CfGridApi / CfScreenTemplate), `engine/` (FormEngine, GridChangeTracker with `ctx_` context, CfScreenParts, Decimal, formula graph, field-state, validation, date-only; pure TS, no DOM, no templates), `registry/` (provideCfEditors / Formatters / Validators / OptionSources, provideCfLookupSource + CfLookupSource, CfRegistry, CfFieldContext; CfDataSource / SaveOutcome are optional template-side types only), `tokens.ts` (CF_TEXT_RESOLVER, CF_ERROR_LOGGER, CF_KEYMAP)
  - `src/text/` → `@cf/ui/text`: `cfText` pipe · `src/date/` → `@cf/ui/date`: DateOnlyAdapter · `src/actions/` → `@cf/ui/actions`: ScreenActionRegistry, `keyHints()`
  - `src/editors/` → `@cf/ui/editors`: built-in editors (text, textarea, number, date, datetime, select, multiselect, radio, checkbox), `cf-lookup` (also the 'lookup' editor), `cf-confirm-chip`, formatters, `provideCfBuiltIns()` (lazy editor chunks + formatters + date adapter). `src/form/` → `@cf/ui/form`: `cf-form`.
  - `src/grid/` → `@cf/ui/grid`: `cf-grid`. `src/shell/` → `@cf/ui/shell`: `cf-app-shell`, `cf-status-bar`. `src/feedback/` → `@cf/ui/feedback`: `cf-banner`, `cf-error-summary` (presentational: inputs, outputs and content slots only; domain chips like rates or branch stay in the app).
  - `styles/`: design tokens, one SCSS partial per design-system component (global `cf-*` classes) and the Material theme bridge; loaded once by `src/styles.scss`.
  - Each entry point is a key in `projects/cf-ui/package.json` `exports` plus a path alias in `Ui/tsconfig.json` (aliases point at source, so the app needs no library build). The library is never packaged or published (D10).
  - Between entry points, import by alias (`@cf/ui/core`), never by relative path. Within one entry point, use relative paths.
- `Ui/src/app/`: CaratFlow itself.
  - `cf-ui.providers.ts`: the only place the app wires `@cf/ui`: tokens → MessageService / ClientLogService, `provideCfBuiltIns()`, then domain editors/validators (e.g. `huid`). Register app-wide here, not in route providers (CfRegistry is root-level). The lookup source is a single token, so a route may provide its own (the playground's fake does).
  - `features/dev/form-playground`: dev-only route `/dev/form-playground` (isDevMode): a mini document template (header + details cf-form, CfScreenParts, F6, draft autosave, fake 50-party lookup). Its default child is the sale document (`sale.entity.ts`, own entities and fake customer/tag lookups) laid out like DocumentTemplate: cf-app-shell, panels, totals rail, cf-error-summary, cf-status-bar.
  - `core/`: app-wide services (MessageService, ApiService, ClientLogService, LoadingService), interceptors, API models
  - `features/**`: screens, built as screen TEMPLATES (see "Components vs templates" below). JSON-configured templates only for masters, lists and reports; the billing counter is hand-built, using `docs/design-system/components/DocumentTemplate` as its layout reference (D8).
- Never read or edit `bin/` or `obj/`.

## Commands
- Frontend (run in `Ui/`): `ng test` (Vitest) runs the app and cf-ui specs; `ng test cf-ui` only the library. `ng build` builds the app; also run `ng build cf-ui` after library changes (it proves the library is self-contained). Lint: `ng lint` (both projects).
- Backend build: `dotnet build CaratFlow.Api`
- Admin commands (in `Api/CaratFlow.Api`): `dotnet run -- migrate clients [--client CODE]`, `dotnet run -- client create --code X --name Y --owner-login L --state-code NN [--owner-password-stdin]`, `dotnet run -- client set-branch-state --client X --branch MAIN --state-code NN`, `dotnet run -- client set-estimate-days --client X --days N` (how long an estimate is valid, 0 to 30), `dotnet run -- client set-cash-limit --client X --amount N` (the cash difference, in rupees, above which closing the day needs a reason; 0 to 100000), `dotnet run -- user reset-password --client X --login NAME` (prints a temporary password once; it must be changed at the next sign-in). Exit 0 = OK, 1 = failed or refused, 2 = bad command line. They use the owner login (`ConnectionStrings:ControlOwner` / `ClientTemplateOwner`); in docker compose: `docker compose run --rm migrate <command>`.
- Run a single spec while iterating; run the full suite before saying a task is done.

## Frontend rules
- Signals only: `input()`, `input.required()`, `output()`, `model()`, `signal()`, `computed()`, `linkedSignal()`. No Reactive Forms (FormGroup/FormControl), no `ngModel`, no RxJS for component state (fine inside HttpClient calls).
- Every component gets separate `.ts`, `.html` and `.scss` files. No inline templates or styles beyond a few lines.
- Material for overlays and complex widgets (dialog, menu, autocomplete panel, datepicker, snackbar, tooltip, …); plain inputs styled by `docs/design-system`. No wrapper libraries. No `@angular/animations`.
- Global styles are already configured: `src/styles.scss` loads the cf-ui tokens and component classes (`projects/cf-ui/styles`, ported from `docs/design-system`), the M3 theme with density -3 and the Material theme bridge; app.config turns ripples and Material animations off; don't re-set them per component. The mat-form-field defaults (`appearance: 'outline'`, `subscriptSizing: 'dynamic'`) are the exception: a component whose template has a mat-form-field adds `viewProviders: [provideCfFormFieldDefaults()]` (@cf/ui/editors), because importing their token in app.config pulls form-field and @angular/forms (≈105 kB) into the initial bundle. Only the lookup dialog and the grid column filter use mat-form-field today. Icons: `<mat-icon fontSet="material-symbols-outlined">`. The font is a committed subset (`Ui/src/icons/`): after using a new icon name run `npm run icons`; `npm test` fails while one is missing.
- All captions, labels and option texts go through `| msg` in app code and `| cfText` inside `projects/cf-ui`. Validation and other messages come from `MessageService.resolve(code, params)`. No hard-coded UI text, no ngx-translate.
- UI text ships as static JSON per language (`en`, `hi`, `gu`), generated at build time from the DB message seed. The DB keeps only owner-editable texts and print templates (D9).
- Use `ng-template` + `ngTemplateOutlet` instead of copy-pasting editor markup across layout branches.

## Components vs templates (docs/cf-ui-design.md §0.7, §6, §6a, §6b)
- **Components never call APIs.** cf-form and cf-grid are presenters: data in through inputs, changes out through `model()`, outputs and their public API (`CfFormApi` / `CfGridApi`, read with `viewChild`). No HttpClient, no data sources, no saving inside them.
- **Templates own data, saving and mode.** The screen template loads, saves ONE payload per document (`parts.saveObj()`), owns `mode` + `initial` (changed together), registers Save/Cancel/F6 as ScreenActions, routes server messages (`parts.routeMessages()`: `header.x`, `lines.add[2].y`), and moves focus between parts on `exitEnd`. Use `CfScreenParts` (a plain class the template creates, never injected) for that bookkeeping.
- **The one exception is `cf-lookup`** (and async `options`): it searches by itself through the injected `CfLookupSource`. It only searches, never saves. A pick writes the value plus every `lookup.map` field in ONE `ctx.setMany(patch, 'lookup')`; editing the text clears them all.
- Lookup ids are server-registered names (`party.supplier`); the client never sends table/column names or SQL.

## Engine rules (projects/cf-ui/src/core/engine)
- **`docs/cf-ui-design.md` is the spec** for the field model, field-state precedence, layouts, grids, registries and components. Read it before changing anything in `projects/cf-ui`; if code and doc disagree, fix one of them in the same change.
- Define a field once as a `FieldDef` in an `EntityDef`. Forms (`FormLayout`) and grids (`GridDef`) reference fields by name only. Definitions are plain JSON: no functions in metadata. Behaviour goes in registries (`provideCf*`) or in the screen via `engine.onChange(field, handler)`.
- All data writes go through `FormEngine.setFields(patch, source)` (templates: `form.set()`; editors: `ctx.set()` / `ctx.setMany()`) or `GridChangeTracker.updateRow(key, patch, source)`. Never write the form value or grid rows directly. Keyboard, AI, scale, barcode and lookup must share one path. A human accepts an AI/scale value with `confirm()`.
- Field visibility/editability comes ONLY from `resolveFieldState` / `resolveGridCellState` (or `engine.stateOf()` / `tracker.stateOf()`). Never re-check raw `access`, `modes`, `key` or `rules` in components.
- Rules live on the TARGET field (`rules: [{ when, then }]`). Rules decide access; `modes`, Detail and keys only cap it.
- Grid per-row/per-cell state is keyed by row key via `cellKey(rowKey, field)`, never by row index.
- Keep the engine framework-light and covered by Vitest specs. New engine behaviour = new spec.
- Keep our `FormEngine`; do not adopt Angular Signal Forms (D11).

## Money, gold and numbers
- Never do arithmetic on money, weights or purity with plain JS numbers. Use `Decimal` (frontend) and `decimal` (C#).
- Storage: weights `NUMERIC(12,3)` in grams, money `NUMERIC(14,2)`, rates per gram `NUMERIC(12,4)` (D5). `NumericScaleTests` fails on a weight- or money-named column with another scale.
- Rounding is half away from zero everywhere. In C# always `Math.Round(x, n, MidpointRounding.AwayFromZero)`.
- Round each line first, then sum the rounded lines. Never round only the document total.
- User input is never silently rounded: too many decimals is a validation error. Only calculated values are rounded, to the target field's `scale`.
- Calculated fields use `formula` (safe parser). Never `eval` / `new Function`.
- The server recomputes and is the source of truth for all totals, fine weight, GST and ledger postings.
- Display numbers with `en-IN` grouping (12,34,567.89). Weights usually 3 decimals, money 2.

## Dates and times
- PostgreSQL runs in UTC.
- Business dates: PostgreSQL `DATE` ↔ C# `DateOnly` ↔ `'YYYY-MM-DD'` string in the UI. Convert with `@cf/ui/core` (`toDateOnly` / `fromDateOnly`); mat-datepicker uses `DateOnlyAdapter` and already stores strings. NEVER `Date.toISOString()` for a business date (shifts IST midnight back one day).
- Users type and read dates as `dd/MM/yyyy`.
- Audit timestamps: `TIMESTAMPTZ` ↔ `DateTimeOffset`, shown in IST.
- Time of day: `TIME` ↔ `TimeOnly`.

## Backend rules
- Two database logins (D17): migrations, seeds and the CLI use the owner (`ConnectionStrings:ControlOwner` / `ClientTemplateOwner`); the running API uses `caratflow_app` (`ConnectionStrings:Control` / `ClientTemplate`), which owns nothing and has data rights only. Production migrates only through the CLI (`migrate` compose service); the API refuses to start on an owner or superuser login, a missing grant or a pending script (`AppRoleCheck`). A new client table gets its rights from default privileges (an append-only one also needs its `REVOKE` and an entry in `AppRoleCheck`); a new schema or control table needs explicit grants in its migration AND an entry in `AppRoleCheck`.
- Database per client (D1): the control DB `caratflow_control` holds the client list, logins and subscriptions; each client has its own database. Client databases have no `tenant_id` / `client_id` column anywhere and no RLS. Say "client", never "tenant", in code and docs.
- `branch_id` stays on branch-owned rows (D2).
- The acting user and branch are set per transaction with `set_config('app.current_user_id', x, true)` and `set_config('app.current_branch_id', x, true)` (`true` = transaction-local). Never a session-level `SET`: pooled connections would leak them to the next request (D3).
- Vertical slice per feature: endpoint/controller, request/response records, repository, and SQL live together in the feature folder.
- Dapper + Npgsql only (no EF Core). Repositories extend `BaseRepository<TEntity, TKey>`; batch saves use `SaveObj<T>` and run Delete → Update → Add in one transaction.
- Always use parameterized SQL. Never interpolate user input into SQL. `orderBy` goes through the SortableColumns whitelist.
- Optimistic concurrency (D4): entities implement `IHasRowVersion`; the audit trigger increments an integer `row_version` on every update; updates/deletes check it and throw 409 `CONCURRENCY_CONFLICT`. The client sends `rowVersion` back unchanged. `updated_at` is audit only, never a concurrency token. Tables without the audit trigger set `RowVersionColumn => null`.
- Posted documents are append-only (D6): no edit or delete. Header entities implement `IPostedDocument` and BaseRepository then refuses changes to rows stored as POSTED/VOID. A repository extends `DocumentRepository<T>` only once voiding that document also undoes its effects: a `[Scoped]` one is registered automatically and switches on its void endpoint. `sales.invoice` extends plain `BaseRepository`: a bill is voided by its own endpoint (`POST api/sales/invoices/{id}/void`, migration 116, `sales.void`), which also puts the pieces back in stock and records the refunds. Every document table also gets the DB guard in its migration: `CALL core.attach_posted_guard('schema.header')` and `CALL core.attach_posted_guard('schema.lines', 'schema.header', 'fk_col')`. Through the generic endpoint (`POST api/documents/{docType}/{id}/void`, no document type uses it yet) only the `OWNER` role voids, with a reason, and only a document of the signed-in branch; corrections go through a credit note.
- PAN (D7): only through `IPanProtector` (AES-GCM, key id byte for rotation, per-client keys via HKDF): `pan_enc` + `pan_hmac` (lookup) + `pan_last4` (display). Never store or log it in plain text. Keys come from user-secrets (dev) or `Pan__*` env vars, never appsettings; the API refuses to start without them. The client code feeds the key derivation: never rename a client code. No `aadhaar_last4`.
- Errors: throw via `AppErrors.*` with a message code (and `field` for INLINE errors). Every new code needs a constant in `MessageCodes` and a row in a seed script.
- Responses use the `ApiResponse<T>` envelope with trace ID.
- Client migrations must be backward compatible for one release: the previous API version must still run on the migrated schema, because a client database can be migrated (by `migrate clients` or a new instance starting) while the previous API version is still serving it, and a rollback leaves the new schema in place. Add columns nullable or with a default; drop or rename a column/table only in a later release, once no deployed version uses it. Never rewrite an applied script.
- Each client's schema version (last client script, `migrated_at`, status, error) is recorded in `control.client` by every migration run.
- New tables get the audit columns (`created_at/by`, `updated_at/by`, `row_version`, plus `is_active`, `discontinued_at/by` for masters) so `core.sync_audit_triggers()` attaches the trigger.
- Change history (D15): a new master or business table gets `CALL audit.attach_row_history('schema.table')` in its migration (list extra secret columns in `p_hidden`) and joins `ChangeHistoryTables` plus the report's table options. `audit.row_change` is append-only; secrets are only ever stored as "changed".
- Respect branch and fiscal-year isolation in every query that reads transactional data.
- Stock counts (D20): every change of a tag's status or branch must lock or update the tag row BEFORE it inserts its `stock_movement` row, because a count compares movement ids. A new `movement_type` needs a place in `StockCountSql.Result` and in the D20 case table.
- Evening summary (D23): a new kind of document that moves money or stock needs a part in `SummarySql.Uncounted` and a line in `SummaryLines`, else the owner never hears of it. Never add customer data or free text to the stored content.
- Old gold (D22): packets and their moves are written ONLY by the SECURITY DEFINER triggers of migrations 130 and 131 (sent out, melted, sold, used); never give the app login more than SELECT there. `OldGoldWaiting` stays blind: no weight, touch, value or description in it, nor in any other answer before the weighing is stored. A new way to post or void a bill needs nothing extra: the triggers sit on `sales.invoice`. A new way out of the safe needs its own `place`, its kind in `SummarySql.Uncounted`, and `give_back` must refuse the void.
- Purchases (D27): numbers, account and a linked tag's supplier and cost are written ONLY by the SECURITY DEFINER triggers of migrations 132, 134 and 135 (a payment's names, cash total of the day and copy numbers, a return's shares, the tag's `SENT_BACK` and its movement too). Lock order for everybody: branch (shared) → supplier or customer → cash locks → tags by id → bill lines by id → number series. A return line never names the bill line of a tagged piece (its foreign key would lock it). What is due is worked out by `SupplierAccounts` over ALL branches and cut to one afterwards, never stored. `inventory.tag.purchase_line_id` never changes; a new way to make tags passes it through or leaves it NULL. Supplier money and customer money (`ledger`) are never one balance. What went back is read through the view `purchase.valid_return_line` only, and a share comes from `purchase.goods_share` / `gst_share` only. Named money is found by ACCOUNT ROW id, never by a document's id.
- New client migrations take a number ABOVE the highest one on main, never a reserved lower one: a new database runs scripts in number order, an existing one runs a late lower number last.
- Tag labels (D26): never a cost, supplier, making or price on a label or in `TagLabelDto`. Anything new on the label also goes into `TagLabelService.Content` and `inventory.tag_label_print`, else "label out of date" misses its change.

## Keyboard-first UX
- Enter moves to the next editable field (Shift+Enter back), following `FormEngine.focusOrder()`. Textareas and buttons excepted.
- F2 on a field with `lookup` opens its lookup; cf-lookup writes the pick plus every `lookup.map` field in one `ctx.setMany(patch, 'lookup')`.
- Screen-level actions (save, add row, print, …) are registered as `ScreenAction`s with shortcuts in the action registry, never as ad-hoc keydown handlers.
- Add `data-cf-field` / `data-cf-action` attributes so tests, screen readers and browser agents can find things.

## AI features
- AI is a separate module behind the `ai` feature flag (`core.system_settings.enabled_modules`). The core ERP must build and work fully with it disabled.
- AI never bypasses business rules: it reads via `describe()` / the action registry and writes via the same engine write path with `source: 'ai'`.
- AI-filled values stay visibly marked until a human confirms them, and their source is recorded in the audit trail.

## How to work with me
- Challenge my ideas: point out race conditions, rounding drift in gold math, audit/security gaps, multi-branch edge cases and over-engineering before implementing.
- Suggest improvements that speed up the billing counter, prevent calculation errors or simplify GST compliance.
- I'm a master's student building deep understanding: when you use a newer Angular/.NET/TS feature, add a short comment explaining what it is and why it's used.
- Keep changes small and reviewable; build and test before reporting done.
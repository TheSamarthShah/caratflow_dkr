# CaratFlow

ERP, inventory and bookkeeping for Indian jewellery retailers, wholesalers and manufacturers.
Backend: ASP.NET Core Web API + Dapper + PostgreSQL. Frontend: Angular 22 (standalone, zoneless) + Angular Material 22.
Users work at fast billing counters on modest hardware: speed, keyboard flow and correct gold/cash math matter more than visual polish.

## Repo layout
- `CaratFlow.Api/`: .NET API, vertical slices per business domain
  - `Common/`: shared infrastructure (BaseRepository, TransactionRunner, AppException/AppErrors, MessageService, GlobalExceptionHandler, ApiResponse)
  - `Database/Scripts/`: DbUp versioned migrations (never edit an applied script; add a new numbered one)
  - `Database/Seed/`: idempotent seeds (`ON CONFLICT DO NOTHING`), run always
- `Ui/projects/cf-ui/`: **general-purpose** library `@cf/ui` (design: `docs/cf-ui-design.md`). It must stay CaratFlow-free: no jewellery or GST terms, no imports from `src/app` (ESLint enforces), no app services. The app plugs in through tokens.
  - `src/core/` → `@cf/ui/core`: `models/` (FieldDef, LookupDef, EntityDef, FormLayout, GridDef, GridQuery, SaveObj, FieldMessage, `screen.ts`: CfPart / CfFormApi / CfGridApi / CfScreenTemplate), `engine/` (FormEngine, GridChangeTracker with `ctx_` context, CfScreenParts, Decimal, formula graph, field-state, validation, date-only; pure TS, no DOM, no templates), `registry/` (provideCfEditors / Formatters / Validators / OptionSources, provideCfLookupSource + CfLookupSource, CfRegistry, CfFieldContext; CfDataSource / SaveOutcome are optional template-side types only), `tokens.ts` (CF_TEXT_RESOLVER, CF_ERROR_LOGGER, CF_KEYMAP)
  - `src/text/` → `@cf/ui/text`: `cfText` pipe · `src/date/` → `@cf/ui/date`: DateOnlyAdapter · `src/actions/` → `@cf/ui/actions`: ScreenActionRegistry
  - `src/editors/` → `@cf/ui/editors`: built-in editors (text, textarea, number, date, datetime, select, multiselect, radio, checkbox), `cf-lookup` (also the 'lookup' editor), `cfFieldErrorState`, formatters, `provideCfBuiltIns()` (lazy editor chunks + formatters + date adapter). `src/form/` → `@cf/ui/form`: `cf-form`.
  - Later: `@cf/ui/grid` (cf-grid). Each entry point is a key in `projects/cf-ui/package.json` `exports` plus a path alias in `Ui/tsconfig.json` (aliases point at source, so the app needs no library build).
  - Between entry points, import by alias (`@cf/ui/core`), never by relative path. Within one entry point, use relative paths.
- `Ui/src/app/`: CaratFlow itself.
  - `cf-ui.providers.ts`: the only place the app wires `@cf/ui`: tokens → MessageService / ClientLogService, `provideCfBuiltIns()`, then domain editors/validators (e.g. `huid`). Register app-wide here, not in route providers (CfRegistry is root-level). The lookup source is a single token, so a route may provide its own (the playground's fake does).
  - `features/dev/form-playground`: dev-only route `/dev/form-playground` (isDevMode): a mini document template (header + details cf-form, CfScreenParts, F6, draft autosave, fake 50-party lookup).
  - `core/`: app-wide services (MessageService, ApiService, ClientLogService, LoadingService), interceptors, API models
  - `features/**`: screens, built as screen TEMPLATES (see "Components vs templates" below).
- Never read or edit `bin/` or `obj/`.

## Commands
- Frontend (run in `Ui/`): `ng test` (Vitest) runs the app and cf-ui specs; `ng test cf-ui` only the library. `ng build` builds the app; also run `ng build cf-ui` after library changes (it proves the library is self-contained). Lint: `ng lint` (both projects).
- Backend build: `dotnet build CaratFlow.Api`
- Run a single spec while iterating; run the full suite before saying a task is done.

## Frontend rules
- Signals only: `input()`, `input.required()`, `output()`, `model()`, `signal()`, `computed()`, `linkedSignal()`. No Reactive Forms (FormGroup/FormControl), no `ngModel`, no RxJS for component state (fine inside HttpClient calls).
- Every component gets separate `.ts`, `.html` and `.scss` files. No inline templates or styles beyond a few lines.
- Native Angular Material only (mat-form-field, mat-select, mat-table, …). No wrapper libraries. No `@angular/animations`.
- Global M3 theme with density -3 (`src/styles.scss`, also the `--cf-*` theming variables) and `subscriptSizing: 'dynamic'` (app.config) are already configured: don't re-set them per component.
- All captions, labels and option texts go through `| msg` in app code and `| cfText` inside `projects/cf-ui`. Validation and other messages come from `MessageService.resolve(code, params)`. No hard-coded UI text, no ngx-translate.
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

## Money, gold and numbers
- Never do arithmetic on money, weights or purity with plain JS numbers. Use `Decimal` (frontend) and `decimal` (C#).
- Rounding is half away from zero everywhere. In C# always `Math.Round(x, n, MidpointRounding.AwayFromZero)`.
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
- Vertical slice per feature: endpoint/controller, request/response records, repository, and SQL live together in the feature folder.
- Dapper + Npgsql only (no EF Core). Repositories extend `BaseRepository<TEntity, TKey>`; batch saves use `SaveObj<T>` and run Delete → Update → Add in one transaction.
- Always use parameterized SQL. Never interpolate user input into SQL. `orderBy` goes through the SortableColumns whitelist.
- Optimistic concurrency: entities implement `IHasRowVersion`; updates/deletes check `updated_at` and throw 409 `CONCURRENCY_CONFLICT`. The client must send `updatedAt` back exactly as received (never parse it into a JS `Date`: microseconds are lost). Tables without the audit trigger set `RowVersionColumn => null`.
- Errors: throw via `AppErrors.*` with a message code (and `field` for INLINE errors). Every new code needs a constant in `MessageCodes` and a row in a seed script.
- Responses use the `ApiResponse<T>` envelope with trace ID.
- New tables get the audit columns (`created_at/by`, `updated_at/by`, plus `is_active`, `discontinued_at/by` for masters) so `core.sync_audit_triggers()` attaches the trigger.
- Respect branch and fiscal-year isolation in every query that reads transactional data.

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
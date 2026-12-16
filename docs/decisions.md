# Architecture decisions

Settled decisions. `AGENTS.md` and `docs/cf-ui-design.md` follow them; change a decision here first, then the docs and code.

| # | Area | Decision |
|---|---|---|
| D1 | Clients | Database per client. Control DB `caratflow_control` holds the client list, logins and subscriptions; one database per client. Client databases have no `tenant_id` / `client_id` column anywhere and no RLS. Naming in code and docs: "client", never "tenant". |
| D2 | Branches | `branch_id` stays on branch-owned rows. |
| D3 | Session context | Acting user and branch are set per transaction with `set_config('app.current_user_id', x, true)` and `set_config('app.current_branch_id', x, true)`. Never a session-level `SET`. |
| D4 | Concurrency | Integer `row_version`, incremented by the audit trigger. Not `updated_at`. |
| D5 | Numbers | Weights `NUMERIC(12,3)` grams, money `NUMERIC(14,2)`. Rates per gram are not money: `NUMERIC(12,4)` (per-kg quotes need 3+ decimals per gram). Round each line, then sum. Half away from zero (C#: `MidpointRounding.AwayFromZero`). |
| D6 | Posted documents | Append-only: no delete or edit, enforced by `BaseRepository` and a database trigger. Void with a reason, only by the `OWNER` role (the provisioned owner, distinct from `ADMIN`). Corrections by credit note. |
| D7 | Personal data | PAN encrypted (AES-GCM) plus an HMAC for lookup, keys derived per client (HKDF) from master keys kept outside the repo. `aadhaar_last4` dropped. |
| D8 | Screens | Billing counter is hand-built. JSON templates only for masters, lists and reports. No `cf-document-screen`; `DocumentTemplate` stays in the design system as the layout reference for the billing screen. |
| D9 | UI text | Static JSON per language (`en`, `hi`, `gu`), generated from the DB message seed at build time. The DB keeps only owner-editable texts and print templates. |
| D10 | Library | Keep `projects/cf-ui` and its lint rule. No packaging. |
| D11 | Forms | Keep our `FormEngine`. Do not adopt Angular Signal Forms. |
| D12 | Masters & reports | Screen configs (master, report) are `.json` files today and move to the DB later: plain data, checked at runtime by `validateScreenConfig` (also run over every file in a spec) and in the editor by a JSON Schema. Masters are never hard-deleted: an `isActive` flag deactivates them. Daily rates are add-only (a correction is a newer entry, so rate history never changes). New parties are shared across branches (`branch_id` NULL); new rates belong to the current branch unless marked "all branches". |
| D13 | Deployment | One capsule per client: each client gets its own API deployment and databases (control DB with one client row + the client DB). `Client:Code` (`CLIENT_CODE` env) names the capsule's client: sign-in then asks only for login and password, another client code is refused, and a token whose client (id AND code claim `ccd`) is not that client gets 401. The multi-client plumbing of D1 stays (control DB, routing, `client create` / `migrate clients`) and works with one row; leaving `Client:Code` unset re-enables code-based sign-in (tests, a future shared host). Each capsule has its own JWT signing key and PAN keys. Never change a client code once PANs are stored (it feeds the PAN keys). |

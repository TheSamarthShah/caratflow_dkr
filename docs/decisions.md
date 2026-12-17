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
| D14 | Staff, sessions & passwords | See **D14 in detail** below. Roles map to permissions in code (`RolePermissions`); staff are managed on the Users master by OWNER and ADMIN (`users.manage`); masters rule of D12 applies (never hard-deleted). |
| D15 | Change history | See **D15 in detail** below. One append-only table `audit.row_change`, filled by an AFTER row trigger (raw SQL is recorded too): table, row key, operation, changed columns only with old and new values, user, branch, database login, time, transaction id. Secrets are stored only as "changed". New tables get it with `CALL audit.attach_row_history('schema.table')`. Read through the "Change history" report (`audit.view`: OWNER, ADMIN, AUDITOR). |

## D14 in detail: staff users, sessions and passwords

### Role × action

| Action (permission) | OWNER | ADMIN | MANAGER | CASHIER | AUDITOR |
|---|:-:|:-:|:-:|:-:|:-:|
| View rates (`rates.view`) | ✓ | ✓ | ✓ | ✓ | ✓ |
| Add a rate for the current branch (`rates.add`) | ✓ | ✓ | ✓ | | |
| Add a rate for all branches (`rates.addAllBranches`) | ✓ | ✓ | | | |
| View parties (`parties.view`) | ✓ | ✓ | ✓ | ✓ | ✓ |
| Add / edit parties (`parties.edit`) | ✓ | ✓ | ✓ | ✓ | |
| Change credit limits (`parties.editLimits`) | ✓ | ✓ | ✓ | | |
| Deactivate parties (`parties.deactivate`) | ✓ | ✓ | ✓ | | |
| Void posted documents (`documents.void`, D6) | ✓ | | | | |
| Manage staff users, reset passwords (`users.manage`) | ✓ | ✓ | | | |
| Read the change history (`audit.view`, D15) | ✓ | ✓ | | | ✓ |

An unknown role (column default `STAFF`, a typo) gets the read-only set (AUDITOR without `audit.view`): failing closed.

### Rules on staff users (checked by the server, inside one client-DB transaction that locks the active OWNER rows)
- Only an OWNER creates, edits, promotes to or demotes from OWNER, and only an OWNER resets an OWNER's password. An ADMIN does everything else.
- Nobody deactivates or demotes the last active OWNER (`USER_LAST_OWNER`). Two parallel demotions are serialized by the owner lock, so one of them fails.
- Nobody changes their own role (`USER_OWN_ROLE`) or deactivates themselves (`USER_SELF_DEACTIVATE`), and nobody resets their own password (use "change my password").
- Users are never deleted; `is_active = false` ends their sessions (`DISABLED`) and blocks sign-in. The login name (`core.users.id` = `control.client_login.login_name`) never changes.

### Two databases, one user
A user is a row in the client DB (`core.users`, role, branch, active) plus a login in the control DB (`control.client_login`, password hash). There is no distributed transaction, so the order is fixed:
1. **Client DB first** (user row, in a transaction with the business rules above). It is the source of truth for role and active.
2. **Control DB second** (login with a generated temporary password and `must_change_password = true`). Insert is `ON CONFLICT DO NOTHING`, so it is safe to repeat. The save answer (`Cache-Control: no-store`) carries that temporary password once, only when this save created the login, and the screen shows it at once (hidden until "Show", with "Copy"). No password is ever sent *to* the server by the Users screen. If it was lost, **Reset password** hands out a new one.

If step 2 fails, the user exists but cannot sign in (no login = no way in, nothing gained). The API answers `USER_LOGIN_NOT_CREATED`, the list shows "Has sign-in" unticked, and saving the same user again completes the login. The opposite order would leave a login with no user, which can sign in to nothing but blocks the login name.
Password writes use the same order: client DB `tokens_valid_after` first (cuts off existing access tokens), then the control-DB hash, then revoke refresh sessions. If the control-DB write fails, the old password still works and open access tokens are already cut off: the user signs in again and the change is retried. Nothing is left half-trusted.

### Sessions (S1 + S2)
| Setting | Value |
|---|---|
| Access token (JWT) | 30 min (`Jwt:AccessTokenMinutes`) |
| Refresh session idle timeout | 12 h |
| Refresh session absolute lifetime | 24 h, never extended |
| Reuse grace window | 60 s after a token was rotated |
| Client retry after a failed refresh | 5 s, 10 s, then every 30 s |
| Role / active cache | 30 s (`UserAccessCache`), cleared on every change made by this API |
| Token cut-off | `core.users.tokens_valid_after`: an access token issued before it gets 401 |

Refresh tokens rotate on every use. A rotated token used again **after** the grace window revokes the whole session (`REUSE`, theft). Used again **inside** the window it gets a new access token, and, while the replacement has never been used and the session has fewer than 4 live tokens, also a new sibling cookie, so a lost refresh response (Wi-Fi drop, reload) no longer signs the cashier out. Once either copy is rotated, the other copy is a rotated token and the normal rules apply.
What a thief gains: only someone who already holds a copy of a token rotated less than 60 s ago, whose successor is still unused, gets a working sibling. That is the same as stealing the live cookie a minute later; the 24 h absolute limit still applies and the first rotation by either side makes the other side's next refresh look like reuse, which ends the session for both. Accepted: losing the cashier's session on a flaky counter Wi-Fi was a daily cost; this adds no new way to steal a cookie.

### Lockout thresholds (S1, `LoginThrottle`, window 15 min, block 15 min, delay 1-2-4-8 s, max 8 s)
| Key | Delay after | Block after |
|---|---|---|
| Login + IP | never | 10 failures |
| Login (any IP) | 20 failures | 50 failures |
| IP (any login) | 30 failures | 200 failures |

"Change my password" checks the current password through the same throttle.

### Passwords
- Minimum 8, maximum 128 characters; no forced symbol or digit rules; must differ from the current one.
- **Change my password** asks for the current password, then revokes every other session of the login (`PASSWORD_CHANGED`) and signs this device in with a fresh session.
- **Reset password** by OWNER or ADMIN (ADMIN not for an OWNER) sets a 10-character temporary password, shown once, with `must_change_password`. Sign-in with it answers `PASSWORD_CHANGE_REQUIRED` (403, no tokens); the user sets a new password through `POST api/auth/password/expired` and is signed in.
- Both revoke the user's sessions through `RevokeAllForLoginAsync`, set `tokens_valid_after` (so open access tokens stop within one cache period, ≤30 s) and clear the role cache.
- **Owner locked out:** `dotnet run -- user reset-password --client CODE --login NAME` (server shell only) prints a temporary password once, with the same forced change. It warns, but does not reactivate, when the login or user is inactive.

## D15 in detail: change history

### What is recorded (migration 109)
- `audit.record_row_change()` runs AFTER INSERT, UPDATE and DELETE, for each row, in the same transaction as the change. A rolled-back save leaves no history. It runs after every BEFORE trigger, so it sees the row as stored.
- **UPDATE**: only the columns whose value changed, as `{"col": {"old": .., "new": ..}}`. An update that changes nothing but skipped columns writes no row. **INSERT**: every non-null column as `new`. **DELETE**: every non-null column as `old`.
- **Who and where**: `app.current_user_id` and `app.current_branch_id` (D3). Without them (CLI, psql, a background job) the change is still recorded, with no user: the report shows "System". `db_role` keeps the database login, so a raw SQL edit names who ran it. `tx_id` (`pg_current_xact_id()::text::bigint`) groups one save.
- **Hidden** (stored only as `{"changed": true}`, never the value): `pan_enc`, `pan_hmac`, `password_hash` on every table, any column whose name ends in `_enc`, `_hmac` or `_hash` or contains `password`, `secret` or `token`, plus per-table extras. `pan_last4` is recorded normally (it is shown on screen).
- **Skipped** (not recorded): `created_at`, `created_by`, `updated_at`, `updated_by`, `row_version`. The history row already says who and when.
- **Password changes and resets**: `core.users.tokens_valid_after` moves on every password write (D14) and is hidden, so the history shows who changed or reset whose password, never anything about the password. The report labels it "Password changed or reset".

### Where
- Attached to `core.branches`, `core.users`, `core.parties`, `core.metal_purities`, `core.units`, `core.tax_rules`, `core.system_settings`. A new table gets it with one line in its migration: `CALL audit.attach_row_history('schema.table' [, p_hidden => ARRAY[..]] [, p_skip => ARRAY[..]])`. The procedure reads the primary key (a table without one is refused) and refuses unknown column names, so a typo can't leave a secret recorded. `ChangeHistoryTables` in the API lists the same tables (a test compares it with the triggers).
- Not attached: `core.daily_rates` (add-only per D12, every row already keeps `created_by`, `created_at` and `branch_id`, so it is its own history) and the text tables (`app_messages`, translations, languages).
- A table with history refuses TRUNCATE (`CFH02 HISTORY_TRUNCATE_REFUSED`): TRUNCATE skips row triggers, and a "truncated" note could not keep the lost values.

### Append-only and its limit
- UPDATE, DELETE and TRUNCATE on `audit.row_change` are refused by triggers (`CFH01 HISTORY_APPEND_ONLY`), as for posted documents (script 103).
- **Limit**: triggers stop ordinary SQL, not the table owner. Today the API connects as the database owner, which can `DISABLE TRIGGER`, drop the table or INSERT invented history rows; a superuser can also skip triggers (`session_replication_role = replica`).
- **Proposed, not built: role `caratflow_app`** for the API. A login that owns nothing: DML on business tables, only SELECT on `audit.row_change`, no ALTER, so it cannot disable a trigger or write history by hand. The recording function is already `SECURITY DEFINER` (pinned `search_path`), so it keeps writing history for that role without an INSERT grant. Migrations keep running under the owner role through a separate connection string.

### Report
- `POST api/audit/history`, permission `audit.view` (OWNER, ADMIN, AUDITOR). Filters: table (only the list above), record key, user login, Indian calendar days (at most 366; blank = the last 30 days). Times are shown in IST with seconds.
- One line per changed column of an UPDATE; an INSERT ("Created") and a DELETE are one line each, their values stay in `audit.row_change`. Hidden columns and password lines have no values.
- Not limited to the signed-in branch: these tables are client-wide masters and users sign in to any branch. Branch is a column and could become a filter.
- Column names are shown as stored (`full_name`); mapping them to field captions is a later step.

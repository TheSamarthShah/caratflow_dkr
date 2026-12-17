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

An unknown role (column default `STAFF`, a typo) gets the AUDITOR set: failing closed.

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

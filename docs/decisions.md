# Architecture decisions

Settled decisions. `AGENTS.md` and `docs/cf-ui-design.md` follow them; change a decision here first, then the docs and code.

| # | Area | Decision |
|---|---|---|
| D1 | Clients | Database per client. Control DB `caratflow_control` holds the client list, logins and subscriptions; one database per client. Client databases have no `tenant_id` / `client_id` column anywhere and no RLS. Naming in code and docs: "client", never "tenant". |
| D2 | Branches | `branch_id` stays on branch-owned rows. |
| D3 | Session context | Acting user and branch are set per transaction with `set_config('app.current_user_id', x, true)` and `set_config('app.current_branch_id', x, true)`. Never a session-level `SET`. |
| D4 | Concurrency | Integer `row_version`, incremented by the audit trigger. Not `updated_at`. |
| D5 | Numbers | Weights `NUMERIC(12,3)` grams, money `NUMERIC(14,2)`. Rates per gram are not money: `NUMERIC(12,4)` (per-kg quotes need 3+ decimals per gram). Round each line, then sum. Half away from zero (C#: `MidpointRounding.AwayFromZero`). |
| D6 | Posted documents | Append-only: no delete or edit, enforced by `BaseRepository` and a database trigger. Void with a reason, only by the `OWNER` role (the provisioned owner, distinct from `ADMIN`). One exception: a sales bill is voided through its own endpoint by `sales.void` (OWNER, ADMIN, MANAGER, CASHIER; migration 116), which also records the refunds and puts the pieces back in stock (D18 "Void"). Corrections by credit note. |
| D7 | Personal data | PAN encrypted (AES-GCM) plus an HMAC for lookup, keys derived per client (HKDF) from master keys kept outside the repo. `aadhaar_last4` dropped. |
| D8 | Screens | Billing counter is hand-built. JSON templates only for masters, lists and reports. No `cf-document-screen`; `DocumentTemplate` stays in the design system as the layout reference for the billing screen. |
| D9 | UI text | Static JSON per language (`en`, `hi`, `gu`), generated from the DB message seed at build time. The DB keeps only owner-editable texts and print templates. A code the server sends WITHOUT its text (a warning code, a stored value the screen shows through a prefix such as `TAG_STATUS_`) needs scope CLIENT or BOTH, else the browser shows the bare code; `ClientTextTests` lists every such code. Languages: see **D9 in detail** below; what is printed, logged or typed stays English. |
| D10 | Library | Keep `projects/cf-ui` and its lint rule. No packaging. |
| D11 | Forms | Keep our `FormEngine`. Do not adopt Angular Signal Forms. |
| D12 | Masters & reports | Screen configs (master, report) are `.json` files today and move to the DB later: plain data, checked at runtime by `validateScreenConfig` (also run over every file in a spec) and in the editor by a JSON Schema. Masters are never hard-deleted: an `isActive` flag deactivates them. Daily rates are add-only (a correction is a newer entry, so rate history never changes). New parties are shared across branches (`branch_id` NULL); new rates belong to the current branch unless marked "all branches". |
| D13 | Deployment | One capsule per client: each client gets its own API deployment and databases (control DB with one client row + the client DB). `Client:Code` (`CLIENT_CODE` env) names the capsule's client: sign-in then asks only for login and password, another client code is refused, and a token whose client (id AND code claim `ccd`) is not that client gets 401. The multi-client plumbing of D1 stays (control DB, routing, `client create` / `migrate clients`) and works with one row; leaving `Client:Code` unset re-enables code-based sign-in (tests, a future shared host). Each capsule has its own JWT signing key and PAN keys. Never change a client code once PANs are stored (it feeds the PAN keys). |
| D14 | Staff, sessions & passwords | See **D14 in detail** below. Roles map to permissions in code (`RolePermissions`); staff are managed on the Users master by OWNER and ADMIN (`users.manage`); masters rule of D12 applies (never hard-deleted). |
| D15 | Change history | See **D15 in detail** below. One append-only table `audit.row_change`, filled by an AFTER row trigger (raw SQL is recorded too): table, row key, operation, changed columns only with old and new values, user, branch, database login, time, transaction id. Secrets are stored only as "changed". New tables get it with `CALL audit.attach_row_history('schema.table')`. Read through the "Change history" report (`audit.view`: OWNER, ADMIN, AUDITOR). |
| D16 | Stock (tags) | See **D16 in detail** below. One row per physical piece in `inventory.tag`; the server computes stone, net and fine weight and refuses different client values; tag numbers come from a per-prefix counter row locked inside the save transaction; billing sells a tag only through a conditional claim (`IN_STOCK` → `SOLD`); every status change writes an append-only `inventory.stock_movement` row in the same transaction. |
| D17 | Database logins | See **D17 in detail** below. Two logins per deployment, plus a read-only one for backups: the owner runs migrations, seeds and the CLI; the running API connects as `caratflow_app`, which owns nothing and has data rights only (no CREATE, ALTER, TRUNCATE or TRIGGER; read-only history; insert-only stock movements and daily rates); the backup service connects as `caratflow_backup`, which may only read (explicit SELECT grants, not `pg_read_all_data`, so no password hashes from `pg_authid`). Production migrates only through the CLI (`migrate` compose service); the API refuses to start as an owner or superuser, with a missing grant, or with a script pending. |
| D18 | Sales invoices | See **D18 in detail** below. Five tables (migration 112). The database checks only maths no tax rule can change; the order of the bill steps lives in C# (`BillCalculator` and `BillRules`, versioned by `tax_rule_version`); D18 in detail lists which CA answers need more than that. Number `PPPP/YYYY/NNNNNN` per branch and financial year, taken only at POST. A DRAFT has no number and claims no tag. POST locks the draft, claims the tags, prices the bill again and refuses it if the price changed or it is neither paid in full nor put on udhaar (D24), writes the lines and the seller snapshot, takes the number and flips the status last; a deferred check at COMMIT refuses a bill that doesn't add up. A branch without complete shop details can't post (`SHOP_DETAILS_MISSING`, migration 113). Legal limits are C# settings, not DB rules. A POSTED or VOID bill prints from what it stored, with an append-only copy count (migration 115). |
| D19 | Estimates | See **D19 in detail** below. A price without a sale (migration 118): own tables and numbers (`PPPP/EYYYY/NNNNNN`), stored as shown, never changed or deleted, no paid amount anywhere, no tag claimed. Priced only by `InvoicePricer`. Turning one into a bill opens a new bill at today's rate and shows old and new total; the bill keeps `estimate_id`. The owner can list estimates whose pieces were never billed. |
| D20 | Stock counts | See **D20 in detail** below. Staff scan every piece; the result says what is missing and what should not be there (migration 119). One open count per branch, any number of people on it, selling goes on. "Expected" comes from a start list and movement ids, never from clocks. Closing stores the result in one statement and changes no stock. Who may not close a count never gets the expected or missing numbers from the server. |
| D21 | Day close | See **D21 in detail** below. At the end of the day the drawer is counted and CaratFlow says whether it is right (migration 120, schema `cash`). Cash without a bill, counts and closings are append-only; a mistake is corrected by an opposite entry. Expected = opening + late cash + cash on bills − cash given back + other cash in − cash out, from the bills list's own sums (`DrawerSums`). The count is blind: the browser has no expected amount until the server answers the count. One closing per branch and day, never changed; the next opening is what was counted less what was taken out. One drawer per branch. |
| D22 | Old gold book | See **D22 in detail** below. Every line of old gold on a posted bill is a packet, made by the database; a second person weighs it blind; the difference and a missing packet reach the owner the same evening (migration 130, schema `oldgold`). Melting is a later step |
| D23 | Evening summary | See **D23 in detail** below. Every evening the owner gets the day in a few lines, on a page and ready to be sent (migration 123, schema `summary`). Written by a worker when the day is closed, or at the shop's time; once per branch and day, never changed. What comes later is in the next one, named as late: found by "in no summary yet", never by clocks. An outbox sends it at most once. Senders today: `off` and a test folder; no WhatsApp yet. |
| D24 | Udhaar (customer accounts) | See **D24 in detail** below. A known customer may pay the rest of a bill later, up to `credit_limit_inr` (migration 124, schema `ledger`). The account is append-only rows and the balance is always their SUM; "still due" is worked out by one class, `AccountSettler`. Receipts have their own numbers and pay the oldest debt first unless the counter says otherwise; a mistake is corrected by an opposite row. One shared check for the cash limit of section 186, per day and per bill. A void refunds what was paid at the counter; later receipts stay as credit. One account across all branches. |
| D25 | Stock import | See **D25 in detail** below. A new shop's stock comes from a CSV file in two steps (migration 125): CHECK writes nothing and names every problem at once, IMPORT repeats the whole check in its transaction and stores all rows or none. The rules are the tag screen's own methods. Old label numbers are kept and move our counter past them. The same rows are imported once per client. No undo. |
| D26 | Tag labels | See **D26 in detail** below. The small label on a piece: shop name, tag number as text and as a QR code, purity, weights, HUID; never a cost, supplier or price (migration 126). Printed by the browser, one label per page, with our own QR encoder. Every opened print is stored and can't be removed; a stock count lists the found pieces whose label was printed again. |
| D27 | Purchases | See **D27 in detail** below. A supplier's bill is stored as on the paper and counts down until every piece of it is tagged; what never gets a tag is closed with a reason (migrations 132 and 133, schema `purchase`). A piece's cost is its share of the bill, worked out by the database under the line's lock. The supplier's account is append-only and separate from the customer's. Step 2 (migration 134): payments with their own numbers, opening balances, what is due and when; cash to a supplier is part of the day close. Step 3 (migration 135): goods sent back with their exact share of goods and GST, the supplier's credit note that a return waits for, money back. Steps 1 to 3 of 4: a fine gold balance comes later |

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
| Void posted documents, every type but sales bills (`documents.void`, D6) | ✓ | | | | |
| Void a posted sales bill, recording the refunds; its pieces go back to stock (`sales.void`, D18 "Void") | ✓ | ✓ | ✓ | ✓ | |
| Manage staff users, reset passwords (`users.manage`) | ✓ | ✓ | | | |
| Add / edit branches: shop details, GSTIN, invoice prefix (`branches.manage`, D18) | ✓ | ✓ | | | |
| Read the change history (`audit.view`, D15) | ✓ | ✓ | | | ✓ |
| View bills and held drafts (`sales.view`, D18) | ✓ | ✓ | ✓ | ✓ | ✓ |
| Price a bill, hold and delete drafts, print posted bills (`sales.bill`, D18) | ✓ | ✓ | ✓ | ✓ | |
| List and open estimates (`sales.view`, D19) | ✓ | ✓ | ✓ | ✓ | ✓ |
| Save and print an estimate, turn one into a bill (`sales.bill`, D19) | ✓ | ✓ | ✓ | ✓ | |
| Scan into the open stock count (`stock.count`, D20) | ✓ | ✓ | ✓ | ✓ | |
| Start, close and cancel a stock count; see what is missing while it is open (`stock.countManage`, D20) | ✓ | ✓ | ✓ | | |
| List stock counts, open and print the result of an ended one (`stock.countView`, D20) | ✓ | ✓ | ✓ | | ✓ |
| Count the drawer and close the day; record opening money (first day only), money added, small expenses and other cash; correct an entry (`cash.count`, D21) | ✓ | ✓ | ✓ | ✓ | |
| Record money taken to the bank or by the owner, also at the closing (`cash.takeOut`, D21) | ✓ | ✓ | ✓ | | |
| List the days, every count and difference, print a day; see the bills list's cash sums for days not yet closed (`cash.view`, D21) | ✓ | ✓ | ✓ | | ✓ |
| See one customer's account, balance and limit (`udhaar.view`, D24) | ✓ | ✓ | ✓ | ✓ | ✓ |
| List everyone who owes, with phone numbers (`udhaar.list`, D24) | ✓ | ✓ | ✓ | | ✓ |
| Post a bill whose rest goes on udhaar (`udhaar.give`, D24) | ✓ | ✓ | ✓ | ✓ | |
| Take money from a customer and give a receipt (`udhaar.receive`, D24) | ✓ | ✓ | ✓ | ✓ | |
| Correct a receipt; pay a customer's credit back (`udhaar.correct`, D24) | ✓ | ✓ | ✓ | | |
| Enter or take back an opening balance (`udhaar.opening`, D24) | ✓ | ✓ | | | |
| Enter a supplier's bill, cancel it, close a line (`purchase.edit`, D27) | ✓ | ✓ | ✓ | | |
| See purchase bills, suppliers' accounts, dues and payments (`purchase.view`, D27) | ✓ | ✓ | ✓ | | ✓ |
| Pay a supplier, take a payment back, print a voucher (`purchase.pay`, D27) | ✓ | ✓ | ✓ | | |
| Send goods back to a supplier, take that back, its credit note, money back (`purchase.return`, D27) | ✓ | ✓ | ✓ | | |
| Enter or take back a supplier's opening balance (`purchase.opening`, D27) | ✓ | ✓ | | | |
| Read the day summaries (`summary.view`, D23) | ✓ | ✓ | | | |
| Change their settings: time, discount limit, sending, phone (`summary.settings`, D23) | ✓ | | | | |
| Import stock from a CSV file, see past imports (`stock.import`, D25) | ✓ | ✓ | | | |
| Print tag labels, set up the label and print a test label (`stock.edit`, D26) | ✓ | ✓ | ✓ | | |
| See how often a piece's label was printed, when and by whom (`stock.countView`, D26) | ✓ | ✓ | ✓ | | ✓ |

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

### Two tabs, two people
The refresh cookie belongs to the browser, not to a tab: when Ravi signs in in tab 2, it is his. Meena's tab 1 must never become Ravi (`SessionService`):
- Each tab remembers whose it is (client, user, branch) until it is signed out there or someone signs in there. A refresh that answers anyone else is not applied, so nothing is sent, or sent again after a 401, as somebody else.
- The tab notices from the storage event on `cf_session`, which names who signed in; a missed event (a sleeping laptop, a frozen tab) is caught when the tab gets the focus or becomes visible again, and the refresh check is the last net. A banner then says who is signed in now and until when this tab's own access token still works. Until then Meena may go on; after it her work stays on the screen and can't be saved.
- Such a tab never writes or removes `cf_session` (removing it signs out Ravi's tab), never calls logout (it ends the cookie's session, Ravi's) and never changes a password (that sets a new cookie): "Sign out" there is local only, and the top bar hides "Change password".
- When `cf_session` names Meena again (she signed in in another tab), the tab takes the session back with one refresh, which is checked again. Nothing else is sent by itself, except the stock count's waiting scans, and only for the person who made them (D20).
- The same person in two tabs works as before: one session, and signing out in one tab signs out the other.
- **Sign in again.** When the session ends in the middle of work ("Keep editing" on the bill) or another person is signed in, the banner offers "Sign in again". It opens `/?again=1` in a new tab (`noopener`), whose sign-in form is filled with this tab's login through the remembered-login entry in storage, never through the address (addresses end up in the history and in server logs). That page sends no refresh at start, so it never takes the session of whoever the cookie belongs to, and closes itself after signing in when the browser allows it. When the same client, user and branch signs in there, the first tab goes on by itself; F10 then holds the bill under that person's name. Anyone else: see above. Nothing is sent by itself.

### Lockout thresholds (S1, `LoginThrottle`, window 15 min, block 15 min, delay 1-2-4-8 s, max 8 s)
| Key | Delay after | Block after |
|---|---|---|
| Login + IP | never | 10 failures |
| Login (any IP) | 20 failures | 50 failures |
| IP (any login) | 30 failures | 200 failures |

"Change my password" checks the current password through the same throttle.

- **Count first.** Every attempt is counted on its three keys in one statement BEFORE its password is checked, and that statement also says whether a key was already blocked. Attempts sent at the same moment are counted one after the other, so no more passwords are tried than the table allows. A blocked attempt tries no password: it is compared with a stand-in hash (the same work), and the answer is the same 401.
- **A correct password takes its own count back**: the login's counters are cleared and the address loses the one count this attempt made, so a shop whose counters share one address never blocks itself. Right password but the client is suspended or the branch is not available: the count goes back too. Attempts made while blocked are counted (the safer choice: a block can't be waited out by guessing faster); a block still resets the count.
- **NGINX** (`Ui/nginx.conf`) adds a request limit per address on `login`, `refresh` and `password/expired`: 60 a minute, burst 40, then 429. It only spares the API; the table above is the rule.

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
- Attached to `core.branches`, `core.users`, `core.parties`, `core.metal_purities`, `core.units`, `core.tax_rules`, `core.system_settings`, and (migration 110) `inventory.item_category`, `inventory.stone_type`, `inventory.tag`, `inventory.tag_stone`, `inventory.tag_huid`, and (migration 112) `sales.invoice`, `sales.invoice_line`, `sales.invoice_old_gold`, `sales.invoice_payment` (`in_stock` skipped: a mirror of the tag status), and (migration 116) `sales.invoice_refund` (append-only, attached anyway so the owner sees the refunds in the same report as the void), and (migration 119) `inventory.stock_count`, and (migration 123) `summary.setting` (`owner_phone` hidden), and (migration 124) `ledger.account_entry`, `ledger.receipt`, `ledger.receipt_bill` (append-only, attached so the owner sees them in the same report), and (migration 126) `inventory.tag_label_setting`. Not `inventory.stock_movement`: it is append-only, so it is its own history. A new table gets it with one line in its migration: `CALL audit.attach_row_history('schema.table' [, p_hidden => ARRAY[..]] [, p_skip => ARRAY[..]])`. The procedure reads the primary key (a table without one is refused) and refuses unknown column names, so a typo can't leave a secret recorded. `ChangeHistoryTables` in the API lists the same tables (a test compares it with the triggers).
- Not attached: `core.daily_rates` (add-only per D12, every row already keeps `created_by`, `created_at` and `branch_id`, so it is its own history), the estimate tables `sales.estimate*` (append-only, D19: the same reason), the other three stock count tables (append-only, D20), `inventory.stock_import` (append-only, D25; the tags it brings in are attached) and the text tables (`app_messages`, translations, languages).
- A table with history refuses TRUNCATE (`CFH02 HISTORY_TRUNCATE_REFUSED`): TRUNCATE skips row triggers, and a "truncated" note could not keep the lost values.

### Append-only and its limit
- UPDATE, DELETE and TRUNCATE on `audit.row_change` are refused by triggers (`CFH01 HISTORY_APPEND_ONLY`), as for posted documents (script 103).
- **The API cannot get around it (D17, migration 111)**: the API connects as `caratflow_app`, which owns nothing and has only SELECT on `audit.row_change`. It cannot `DISABLE TRIGGER`, drop or alter the table, or INSERT, UPDATE or DELETE history rows: the privilege is missing, so PostgreSQL refuses (42501) before any trigger runs. The recording function is `SECURITY DEFINER` (owned by the owner login, pinned `search_path`), so it still writes history for the app; `db_role` (`session_user`) then reads `caratflow_app`.
- **Remaining limit**: the owner login and superusers can still do all of the above (`session_replication_role = replica` skips triggers). They are used only by `migrate` and the CLI, and every change they make through SQL is still recorded with their `db_role` unless they switch the triggers off.

### Report
- `POST api/audit/history`, permission `audit.view` (OWNER, ADMIN, AUDITOR). Filters: table (only the list above), record key, user login, Indian calendar days (at most 366; blank = the last 30 days). Times are shown in IST with seconds.
- One line per changed column of an UPDATE; an INSERT ("Created") and a DELETE are one line each, their values stay in `audit.row_change`. Hidden columns and password lines have no values.
- Not limited to the signed-in branch: these tables are client-wide masters and users sign in to any branch. Branch is a column and could become a filter.
- Column names are shown as stored (`full_name`); mapping them to field captions is a later step.

## D16 in detail: stock tags (migrations 110, 121)

### Weights and rounding
- Stored: weights `NUMERIC(12,3)` in grams, touch `NUMERIC(6,3)` percent copied onto the tag (a later purity change can't move the fine weight of stock already counted).
- Rounding happens in exactly three places, half away from zero, in `TagWeights` (C#), `tag-weights.ts` (preview) and the DB CHECKs (`round(numeric)` rounds half away from zero):
  1. each carat stone line: `grams = round(carats × 0.2, 3)`; a gram line is taken as typed (3 decimals at most, never rounded);
  2. each priced stone line: `amount = round(weight × rate, 2)`;
  3. fine: `round(net × touch / 100, 3)`.
- Stone weight = sum of the ROUNDED line grams; net = gross − stone (exact, no rounding). Net must be above 0.
- Typed values with too many decimals are refused, not rounded. The client may send its own stone, net and fine; a different value is refused (`WEIGHT_MISMATCH`), so a drift between screen and server shows up at once instead of being saved.

### Tag numbers
- Category prefix + at least 5 zero-padded digits (`RG00042`), unique in the whole client database.
- `inventory.tag_number_series(prefix, last_no)`: `INSERT … ON CONFLICT (prefix) DO UPDATE SET last_no = last_no + 1 RETURNING last_no`, run inside the save transaction just before the insert. The row lock makes a second counter wait until the first commits, so two counters never get the same number; a rolled-back save also rolls back its increment.
- No gaps are expected (a rollback undoes the increment, and tags are never deleted), but one would be harmless: a tag number is only a label on a piece, so nothing outside the shop has to account for it. Invoices are different: GST requires a consecutive series per financial year, and a missing number has to be explained to the tax officer, so invoice numbers must never be taken outside the posting transaction.

### Save key (migration 121)
- A save of a NEW tag may carry `header.saveKey`, a random UUID the tag screen makes per piece (`newUuid`, as for bills); `inventory.tag.save_key` is unique where not null (`ux_tag_save_key`). The key stays the same on every try of that piece's save; "Save and next" starts the next piece with a new key. An edit sends none, and the server never changes a stored key.
- The server looks the key up FIRST: found → the answer for the tag already stored (same id, number and warnings), nothing written, no second `ENTRY` movement. Two equal saves at once: the unique index stops the second, which then answers the first one's tag.
- Found at another branch (transferred since): `TAG_SAVE_KEY_OTHER_BRANCH` (409), without that tag.
- Optional, so a tab still open on the previous version keeps working; the current screen always sends it.

### Status and the claim
- `IN_STOCK` → `SOLD` (billing only) or `REMOVED` (reason required). A SOLD or REMOVED tag can't be edited (service check plus DB guard `CFS01`).
- `TagStockService.ClaimAsync` runs inside the invoice transaction: `UPDATE inventory.tag SET status = 'SOLD' … WHERE id = @id AND branch_id = @branch AND status = 'IN_STOCK' AND row_version = @rowVersion RETURNING …`. Under READ COMMITTED the second counter waits for the row lock, re-checks the WHERE after the first commits, and gets no row → `TAG_NOT_AVAILABLE`. Tags are claimed in id order so two bills with the same pieces can't deadlock.
- The claim takes the `row_version` the counter priced from, per tag. Still IN_STOCK at another version → `TAG_CHANGED_SINCE_SCAN` (409): scan again and re-price. Any tag edit moves `row_version`, so this can also ask for a re-scan when the price did not change; that is the safe side. `TagService.SaveAsync` therefore always updates the tag header, even when only a stone line changed.
- Another branch's tag answers `TAG_NOT_AVAILABLE` with its id, never its tag number.
- HUIDs: 6 letters or digits; never on two IN_STOCK tags (partial unique index on `tag_huid(huid) WHERE in_stock`). A missing HUID is a warning (`HUID_MISSING`), not an error: whether a piece needs one is the jeweller's call, not encoded here.

### Who
- View stock: every role. Add / edit, remove / transfer, item categories and stone types: OWNER, ADMIN, MANAGER. Purities: OWNER, ADMIN. Cost: OWNER, ADMIN, MANAGER, AUDITOR; for anyone else the API leaves `costAmount` out of the JSON and refuses to sort or filter by it.

## D17 in detail: database logins (client migrations 111, 117; control migrations 007, 008)

### Two logins
- **Owner** (`POSTGRES_USER`; `ConnectionStrings:ControlOwner` + `ClientTemplateOwner`): owns every schema, table and function. Runs migrations, seeds and the CLI (`migrate control`, `migrate clients`, `client create`, `client set-branch-state`, `client set-estimate-days`, `user reset-password`).
- **`caratflow_app`** (`ConnectionStrings:Control` + `ClientTemplate`, password `APP_DB_PASSWORD`): the running API. Owns nothing. Created `NOLOGIN` by the migrations (no password in git); every `migrate` gives it LOGIN and the password of `ConnectionStrings:Control`, sent to the server as a SCRAM-SHA-256 verifier, so the password never reaches the PostgreSQL log. The role is cluster-wide; one VPS per client (D13) means one cluster per client.
- **`caratflow_backup`** (password `BACKUP_DB_PASSWORD`, O2): the backup service, read-only. Same lifecycle as `caratflow_app`: created `NOLOGIN` by control migration 008, given LOGIN and its password by every `migrate` (as a SCRAM verifier, with the same length and placeholder checks; it must differ from the owner and app passwords). See "The backup login" below.

### What the app may do
| Database | Object | Rights |
|---|---|---|
| Client | every table in every business schema | SELECT, INSERT, UPDATE, DELETE |
| Client | `audit.row_change` | SELECT (history comes only from the `SECURITY DEFINER` trigger) |
| Client | `inventory.stock_movement` (D16), `core.daily_rates` (D12), `sales.invoice_print`, `sales.invoice_refund` (D18), `sales.estimate`, `sales.estimate_line`, `sales.estimate_old_gold` (D19), `inventory.stock_count_start`, `inventory.stock_count_scan`, `inventory.stock_count_piece` (D20), `cash.movement`, `cash.count`, `cash.closing` (D21), `summary.branch_start`, `summary.day_summary`, `summary.day_item`, `summary.message_event` (D23), `inventory.stock_import` (D25), `inventory.tag_label_print` (D26) | SELECT, INSERT |
| Client | `ledger.account_entry`, `ledger.receipt`, `ledger.receipt_bill` (D24) | SELECT, INSERT |
| Client | `purchase.bill`, `purchase.bill_line`, `purchase.bill_cancel`, `purchase.line_close`, `purchase.payment`, `purchase.payment_bill`, `purchase.payment_print`, `purchase.opening`, `purchase.goods_return`, `purchase.goods_return_line`, `purchase.goods_return_print`, `purchase.credit_note`, `purchase.money_back` (D27) | SELECT, INSERT |
| Client | `purchase.account_entry`, `purchase.bill_number_series`, `purchase.payment_number_series`, `purchase.goods_return_number_series`, `purchase.money_back_number_series`, the view `purchase.valid_return_line` (D27) | SELECT (written only by `SECURITY DEFINER` triggers) |
| Client | `ledger.receipt_number_series` (D24) | SELECT, INSERT, UPDATE |
| Client | `inventory.stock_count` (D20), `summary.message`, `summary.setting` (D23), `inventory.tag_label_setting` (D26) | SELECT, INSERT, UPDATE |
| Client | sequences of business schemas | USAGE, SELECT |
| Both | `public.schemaversions` (DbUp journal) | SELECT |
| Control | `control.client` | SELECT (clients are created and migrated by the CLI) |
| Control | `control.client_login`, `control.refresh_token` | SELECT, INSERT, UPDATE |
| Control | `control.refresh_session`, `control.login_throttle` | SELECT, INSERT, UPDATE, DELETE |
| Control | `core.languages`, `core.app_messages`, `core.app_message_translations` | SELECT |

- Never: TRUNCATE, TRIGGER, REFERENCES, CREATE on a schema or the database, TEMP, ownership. `REVOKE ALL ON DATABASE … FROM PUBLIC` leaves CONNECT to the app only.
- No EXECUTE on routines, except the four formulas of a return (`purchase.line_used`, `goods_share`, `gst_share`, `gst_of_agreed`; they only read and calculate, D27): the API calls no other directly, and triggers fire without an EXECUTE check. EXECUTE is revoked from PUBLIC (default privileges too), so only the owner can `CALL` the `attach_*` / `sync_*` helpers.
- **Later client tables**: `ALTER DEFAULT PRIVILEGES` (for the owner login, in each business schema) gives a table or sequence created by a later migration the same rights. An append-only table still needs its own `REVOKE` in its migration. A **new schema** needs `GRANT USAGE` and its default privileges in its migration. **Control tables** get their grants written out by hand (no defaults): exactly what the API uses.

### The backup login (control migration 008, client migration 117)
- **Rights:** CONNECT on the control DB and every client DB, USAGE on every schema, SELECT on every table and sequence. Nothing else: no INSERT/UPDATE/DELETE/TRUNCATE, no CREATE anywhere (TEMP included), no EXECUTE beyond what PUBLIC has, no role memberships, `CONNECTION LIMIT 3`. `BackupRoleTests` checks each refusal (42501), and that the login reads every table, also in a client created later and in a schema created after the migration.
- **Why not `pg_read_all_data`:** on PostgreSQL 18 a member of it can read `pg_authid` and `pg_shadow`, so the SCRAM verifiers of every login (owner included). `pg_dumpall --roles-only --no-role-passwords` needs only `pg_roles`, which PUBLIC may read anyway.
- **Later objects:** global default privileges (`ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS / SELECT ON TABLES / SELECT ON SEQUENCES TO caratflow_backup`, without `IN SCHEMA`) in each database. A new schema, its tables and sequences are covered with no extra line in their migration. They hold only for objects **created by the owner login**, which runs every migration; an object created by another role would not be covered (none is). Tested on PostgreSQL 18.7.
- **Existing databases** get the rights from `migrate control` / `migrate clients` (scripts 008 / 117); a database made later by `client create` runs all client scripts, 117 included; an old backup restored later gets them from the `migrate` that follows every restore.
- **The API refuses it:** `AppRoleCheck` names the backup login ("the backup service's read-only login, never the API's") and refuses any app login that is a member of another role (`pg_read_all_data` included).
- **Restore** is not done with it: `restore.sh` refuses `caratflow_backup` and takes the owner password on stdin, for that one run only (`docs/ops/backup-restore.md`).

### Startup check (`AppRoleCheck`)
- On the app connection, for the control DB and every client DB listed in it. Refuses to start when the login is a superuser, may create roles or databases, replicates, bypasses RLS, owns the database or any object (or is a member of any other role (`pg_read_all_data` included); when a table's rights differ from the table above (missing or extra, named one by one); when a business schema lacks USAGE or grants CREATE; when a sequence lacks USAGE; when a procedure or non-trigger `SECURITY DEFINER` function is executable; or when a run-once script is not in the journal. The message names each problem and the fix (`migrate clients` with the owner login), never a connection string.
- **A schema newer than the code** (the journal holds a client script this version doesn't know: a rollback, or a client migrated before the new version starts). Then a table without an entry may hold FEWER rights than full DML, because later migrations revoke what an append-only table doesn't need; each is a warning in the log. TRUNCATE, TRIGGER, REFERENCES and ownership are refused as before, and nothing changes when no unknown script exists.
- **The release before migration 134 has no such rule and can't START on 134**: it expects full rights on every table it doesn't know. One that is running goes on. So a rollback across 134 needs the database from before it, or a fixed build of the old version. From this release on it works.
- The tests run the whole API on `caratflow_app`, so every test also checks the grants; `AppRoleTests` checks what the app must not do.

### Migrations: CLI only in Production
- Production never migrates at startup: the API process never holds the owner password, so code execution or SQL injection in the API can't reach DDL or the triggers. Docker compose runs a one-shot `migrate` service (same image, owner login, `migrate clients`) and starts `api` only after it succeeded (`service_completed_successfully`), so a deploy is still one `docker compose up -d`.
- Trade-off for one VPS per client (D13): `.env` on the VPS still holds both passwords, so this protects against a compromised API process, not against root on the host. One more compose service, and the existing rule that a migration must keep the previous API version working (the API may run on a schema one script ahead).
- Development: `Database:MigrateOnStartup` (appsettings.Development.json only; refused outside Development) migrates at `dotnet run` with the owner strings, then runs the same startup check on the app login.

## D18 in detail: sales invoices (migrations 112, 113, 114, 115, 116)

### Tables
| Table (`sales.`) | Holds |
|---|---|
| `invoice_number_series` | last number per branch and financial year |
| `invoice` | header: customer snapshot, totals, status, number |
| `invoice_line` | one line per tag (v1 sells tagged pieces only) |
| `invoice_old_gold` | old gold taken in exchange, at the touch the shop tested |
| `invoice_payment` | payments; a bill can be split across modes |
| `invoice_refund` | money handed back when a bill is voided (migration 116), append-only |

The customer is copied onto the bill: a party edited later must not change a posted invoice.

### Seller snapshot (migration 113)
A printed tax invoice must show the seller as they were on the day of the bill, so POST copies them onto it, the same way as the customer:
- `sales.invoice`: `seller_name`, `seller_legal_name`, `seller_address` (address, then "city - PIN" on a second line), `seller_phone`, `seller_state_code`, `seller_gstin`, `seller_bis_no`, plus `posted_at` and `posted_by`.
- `sales.invoice_line`: `item_name` (the category), `purity_name` and `huids` (comma-separated, as printed).
- `core.branches`: `legal_name` and `pincode` (6 digits, not starting with 0).

All columns are nullable (one release of backward compatibility); bills posted before 113 have none of them. The D6 guard compares whole rows and the change history records whole rows, so both cover the new columns without changes (tested).

- **Read with the lock.** POST reads the seller in the same statement that takes the branch row `FOR SHARE` (step 2), and writes the snapshot while the bill is still DRAFT; the status stays the last statement. A branch edit waits for a running post (`FOR UPDATE` on the branch row) and the post sees all old details or, if the edit committed first, all new ones; never a mix (tested both ways).
- **A draft stores no seller.** Calculate and save don't write it, and `GET` of a DRAFT reads names live. `GET` of a POSTED or VOID bill returns only the snapshot, never today's branch or category.
- **Not a price change.** A shop renamed between save and post posts at the saved price: the seller is not part of `SamePrice`.
- `posted_at` and `invoice_date` come from the same `now`, read once. `posted_by` is the posting user. For a POSTED bill from before 113 the API answers `updated_by` (the last writer is the poster); for a VOID one from before 113 it answers nothing, because `updated_by` is then the person who voided it. The poster is never shown as the voider, or the other way round.

### Shop details
POST refuses a branch whose shop details are incomplete, with ONE message, `SHOP_DETAILS_MISSING` (422), listing everything missing: legal name, address, GSTIN, invoice prefix. A blank or invalid value counts as missing. The text says to ask the owner or an admin to complete the branch under Masters > Branches. It is checked before any lock or claim, so a refused post takes no number and leaves its tags IN_STOCK. A GSTIN whose first two digits are not the branch's state is `GSTIN_STATE_MISMATCH`. An inactive branch is `BRANCH_INACTIVE`, at calculate, save and post. Calculate and save return the first two as WARNINGs, so the counter sees them before F9.

### What the database checks, and what it doesn't
- Checked: net = gross − stone; fine = round(net × touch / 100, 3); metal value = round(net × rate, 2); each GST amount = round(taxable × percent / 100, 2); CGST + SGST or IGST, never both; invoice total = taxable + taxes.
- Not checked: the order of the bill steps (discount before or after making, old gold before or after GST, round-off). That lives in `Sales/Billing` (`BillCalculator`, with every unconfirmed rule in `BillRules`), covered by golden-bill tests (`docs/golden-invoices.xlsx`). Each bill stores the `tax_rule_version` that priced it.
- Versions: `v1-assumed` (per-gram making on net weight) and `v1-assumed-gross` (on gross weight, a shop setting). When a second shop setting affects the maths, store a rules-profile snapshot instead of combining names.
- The GST percentage comes only from the line's tax rule (`core.tax_rules`), never from code.
- Limits are C# settings because they can change: cash (section 186, Income-tax Act 2025), PAN (Rule 159, Income-tax Rules 2026), recipient details (GST rule 46). They live in `BillComplianceSettings` and are checked by `BillComplianceChecker`. The seeded `kyc_pan_threshold_inr` in `core.system_settings` is unused.

### What a CA answer changes
Question numbers are those of the sheet "Questions for CA" in `docs/golden-invoices.xlsx`. Every change also gets a new version name and updated golden bills.

| Question | If the answer is | What changes |
|---|---|---|
| Q1 | a different rate on making (5%) | migration: a line stores one rate, checked as round(taxable × percent / 100, 2) |
| Q2 | old gold comes off before GST | `BillCalculator`, after deciding how it is split across the lines |
| Q5 | discount after GST | migration: `line_total` = taxable + GST leaves no place for it |
| Q5 | discount not only against making; no round-off | `BillRules` only |
| Q10 | GST rounded once per bill | migration: GST is checked per line and the header is the sum of the lines |
| Q12 | cash handed back by a void does not reduce the day's cash (section 186), or counts on any day | `InvoiceRepository.CashTakenAsync` only (one statement) |
| Jeweller | per-gram making on gross weight | `BillRules` only |

### Rounding points
Half away from zero, once each; later steps use the rounded value.
1. `metal_value` = round(net × rate, 2)
2. `making_amount`: per gram = round(weight × value, 2); percent = round(`metal_value` × percent / 100, 2); fixed is not rounded
3. `cgst_amount`, `sgst_amount`, `igst_amount` = round(taxable × percent / 100, 2), each on its own
4. old gold `fine_wt` = round(net × touch / 100, 3)
5. old gold `amount` = round(`fine_wt` × rate, 2)
6. `net_payable` = round(invoice total − old gold, 0); `round_off` is the exact difference

Everything else is a copy, a sum or a difference. Rounding fine weight to 1 mg before pricing can move an old-gold amount by up to 0.0005 g × rate (about ₹6.55 at ₹13,100/g).

### Numbers
- `PPPP/YYYY/NNNNNN`, e.g. `MAIN/2627/000123`: branch prefix (`core.branches.invoice_prefix`, 1 to 4 capital letters), financial year April to March, 6 digits. At most 16 characters, the GST limit.
- One consecutive series per branch and financial year. The counter row is locked inside the POST transaction, so a post that fails, even at COMMIT, gives its number back and leaves no gap.
- Only POST takes a number. A held DRAFT never uses one up. A void keeps its number.

### Drafts (`Sales/Invoices`, `api/sales/invoices`)
- The client sends only tag ids with the scanned `row_version`, a discount per line, old gold, payments and the customer. The server reads everything else; a rate or total in the request has no effect.
- Rate: the newest `effective_from` that is not in the future, for this branch or all branches. No rate → `RATE_NOT_SET`. A rate that did not start today (IST) only sets a flag (`rateNotToday`).
- Old gold: the buy rate of the metal's one active `is_fine_reference` purity, gold and silver only.
- Tax rule: named once, in `BillingSettings.TaxRuleCode` (config section `Billing`).
- Tax type: `PlaceOfSupply` (CA Q6 open): customer state ≠ branch state is inter-state. No customer state → the branch's state, and the answer says so (`stateAssumed`). A party without a state still gets `BUYER_DETAILS_REQUIRED` for `custStateCode` at the rule 46 limit; a walk-in does not.
- A walk-in has no GSTIN: a registered buyer must be picked as a party.
- Legal problems are warnings here (cash counts this bill only). POST refuses them.
- Every save re-prices the bill, sets `invoice_date` to today (IST) and replaces all lines, so each save adds change history: save on "Hold", never as autosave.
- A draft claims no tag: two drafts can hold the same tag, and the first to post gets it.
- **Save key (migration 114).** A save of a NEW bill (no id) may carry `saveKey`, a random UUID the counter makes per bill; `sales.invoice.save_key` is unique where not null (`ux_invoice_save_key`). Not `client_key`: "client" is the shop's database (D1).
  - The key is looked up FIRST, before checking and pricing. Found at this branch: the answer is that bill AS STORED, with `alreadySaved = true` and no warnings, and nothing is written. So a repeat can't fail with `RATE_NOT_SET` or `TAG_NOT_AVAILABLE` while the bill is held, and a POSTED bill is answered unchanged. The stored bill is never updated from the repeat.
  - Two equal saves at once both miss the lookup; the unique index stops the second. Its transaction is aborted, so the bill is read on a new connection. Only that constraint, matched by name, is treated so; any other unique violation stays an error.
  - Found at another branch: `INVOICE_SAVE_KEY_OTHER_BRANCH` (409), without that bill.
  - Gone again before it could be read (deleted in between): `CONCURRENCY_CONFLICT`, never a null or a 500. The key is free again, so the next save stores the bill.
  - No key: as before (one release of backward compatibility). With an id the key is ignored; it never changes after the insert (not in the update columns). An all-zero key is refused.
- The generic void endpoint (`api/documents/{docType}/{id}/void`) never voids `sales.invoice`: bills have their own (see Void).

### Posting (`InvoicePostService`, `POST api/sales/invoices/{id}/post`)
The request holds only the draft's id and `row_version`. One transaction:
1. Lock the draft row (`FOR UPDATE`). Another branch's draft → `NOT_FOUND`. Already POSTED → that bill with `alreadyPosted = true`, whatever version was sent (a lost answer, a double Enter): never a second bill. An old version → `CONCURRENCY_CONFLICT`.
2. Lock the branch row (`FOR SHARE`) and read its state, prefix and shop details in the same statement. Incomplete → `SHOP_DETAILS_MISSING`, another state's GSTIN → `GSTIN_STATE_MISMATCH`, inactive → `BRANCH_INACTIVE` (see Shop details). Then read the party, once: the phone locked in step 3 must be the phone stored on the bill.
3. If the bill has cash: the cash locks, then the cash already taken today (below).
4. Claim the tags (`TagStockService.ClaimAsync`, document type `sales.invoice`), each at the `row_version` the counter scanned.
5. Price the bill again from the claimed tags with `InvoicePricer`, the same code that priced the draft. All reads run inside this transaction: a second connection taken while holding locks could empty the pool.
6. Refuse a changed price, then every other problem together: not fully paid, old gold, cash limit, phone, PAN, buyer details.
7. Write the seller snapshot, then the totals, lines (with their names and HUIDs), old gold and payments while the header is still DRAFT. `tag_row_version` is the scanned version, not the one after the claim.
8. Take the number. No number left (999999) → `INVOICE_SERIES_FULL`.
9. Set status, number, financial year, `posted_at` and `posted_by` in the LAST statement. `invoice_date` is today (IST) of the same `now`, read once.

The D6 guard refuses lines under a POSTED header, so `BaseRepository`'s Delete → Update → Add batch must never write the status.

**Lock order**, the same for every post, so two posts can't deadlock: draft → branch (shared) → the customer's row (only with a rest on udhaar, D24) → cash party → cash phone → tags by id → number series. The series comes last because every counter of the branch waits for it. The shared branch lock makes `client set-branch-state` wait for a running post; posts don't block each other with it.

**Price changed.** The customer pays what they were shown. If any weight, rate, percentage, amount or total differs from the draft, or CGST + SGST became IGST, the post is refused with 409 `BILL_PRICE_CHANGED` (`oldNet`, `newNet`) and nothing changes. The counter prices the bill again and shows both totals; the cashier accepts, corrects the payment and posts (see The billing counter). Not compared: the ids of the rate and tax rule rows, the HSN, the rules version's name, the tag number and purity code, the names a line shows (category, purity, HUIDs: a renamed category is not a new price) and the old gold description. The counter's own check (`samePrice` in `bill-model.ts`) ignores exactly the same fields; both say so, and change together. A shop that enters the same rate every morning can still post yesterday's drafts.

**Paid in full, or the rest on udhaar (D24).** Paid must equal net payable, else `BILL_NOT_FULLY_PAID`, unless the counter put the rest on a known customer's account. Old gold worth more than the bill (net payable below 0 after round-off) → `OLD_GOLD_EXCEEDS_BILL`.

**Cash limit (section 186).** Cash from one person in one day must stay below ₹2,00,000, also with two counters at once:
- Transaction-level advisory locks on the party and on the phone, always in that order; then, in a separate statement, the sum of today's cash on POSTED bills matching the party OR the phone. In the same statement the sum would miss the bill it had just waited for.
- Across ALL branches: a deliberate exception to branch isolation (D2), because the limit is per person, not per branch. Only the sum leaves the query.
- Phones are compared by number, not by text: 98765 43210, 09876543210 and +919876543210 are one phone (`PhoneNumbers.Canonical`).
- `CashNeedsPhoneFrom` (`Billing:Compliance`, default 50,000): cash of this much or more on one bill needs a phone or a party, else `CASH_NEEDS_PHONE`. This is our policy, not law: without either, the person can't be recognised on their next bill. Smaller cash bills without a phone are not added up.
- A draft counts only its own cash and shows all of this as warnings.
- **Voided bills (migration 116). ASSUMPTION, CA question 12.** A voided bill's cash still counts as received; cash handed back by its void on the SAME day comes off, per bill at most what that bill took in cash: `cash paid − min(cash refunded that day, cash paid)`, over POSTED and VOID bills of the day. So cash 1,50,000, voided with the cash given back, then 1,50,000 in cash again is allowed; a UPI bill voided with a cash refund opens no room for more cash (tested). A refund on a later day changes nothing (the money was received on the bill's day). This lives in one place, `InvoiceRepository.CashTakenAsync`.

### The billing counter (`Ui/src/app/features/sales`)
- **No money or weight maths in the browser.** Every value comes from `calculate`. Two exact `Decimal` subtractions are the only exception, without rounding: still due = net payable − paid (both from the same answer), and change = cash received − the bill's cash payments. Too little cash shows "short by", never a negative change. F8 adds the due amount to a payment that already has one.
- **A price belongs to one exact request.** It is out of date from the change itself, not from the next request; an answer to an older request is dropped. Post needs an up-to-date price.
- **"Complete row" has two meanings.** To be priced, a payment needs mode and amount, and old gold needs metal, weights and touch. The payment reference and the old gold description are needed only for Hold and Post; otherwise "still due" would be wrong while a UPI reference is typed.
- **The held price is compared once.** The total a bill was held at is compared with the first price of the unchanged reopened bill, and the result is dropped for good at the first change: a bill with another item on it has another total at the same rate.
- **F9 with money due or overpaid** says so and goes to the payments (old gold worth more than the bill: to the old gold). Nothing is saved. The server still checks it when it posts.
- **What to check is in the totals panel**, which stays in view: a count, server messages, notices and warnings (PAN, cash, buyer details, rate not of today). Only what blocks the whole bill (no answer, price changed) is a banner at the top, and the screen scrolls there. The confirm panel repeats the warnings, because it pushes the totals panel down.
- **Post takes a second F9**, a fresh press (`releaseFirst`, cf-ui-design.md section 7): a held F9 never confirms, also where its repeats carry no repeat flag. The first shows the amount, customer, payment modes and warnings. Enter never confirms, because a scanner sends Enter. Reason: a void is a separate, heavier step (refunds, stock, the owner's attention), and F9 sits between F8 and F10.
- **Post = save, compare, post.** Save prices the bill again, and the server compares a post only with that saved price. So the counter first compares the saved bill with what the cashier saw, every line and total, not only net payable. The URL moves to `sales/bill/:id` before the post, so a browser refresh opens the real bill.
- **No answer.** No connection, a timeout (20 s) and ANY 5xx, also one with our error envelope, mean "unknown": the write may be committed and only the read after it failed.
  - Post: the same post is sent again (3 times, then on Alt+R). `alreadyPosted` is a success. The bill stays locked until there is an answer.
  - Save of a new bill: the same save, with the same save key, is sent again in the same way (3 times, then Alt+R). The key is made when the blank bill is shown (from `crypto.getRandomValues`: `crypto.randomUUID` exists only on HTTPS or localhost, and a shop PC may open `http://192.168.x.x`), stays the same for every save until the bill has an id, and a new blank bill gets a new one. A refused save keeps the key, so the next Hold is just as safe. `alreadySaved` is compared with what was sent (`isWhatWeSent`): equal → go on (after F9 the stored bill still passes the "same as what the cashier saw" check before it posts); other content → the stored bill is shown, and a notice says the last changes were not saved; POSTED → it is shown. `CONCURRENCY_CONFLICT` (the held copy was deleted meanwhile) says to hold again.
  - Alt+R after an F9 whose save got no answer only repeats the save: the confirm panel is closed, so it never posts by itself. It says "Bill held. Press F9 to post it."
  - From the first lost answer the status bar says "No answer, trying again (2 of 4)", for a save and for a post: four tries of 20 s plus the waits can lock the bill for 87 s, and a cashier who sees nothing presses refresh.
  - Save of an existing draft: not repeated, as it could fail with a conflict against itself. The counter reads the bill: a new version with our content → go on; the same version → it was not saved; other content → someone else changed it.
- **Leaving with a write under way.** Leaving the bill doesn't take a sent post or save back, so the question is not "discard changes?" but "this bill may still be posted (or held)". The repeats stop, and a late answer changes nothing on the next bill (`shown` in `bill.ts`). The next bill can be posted at once: Hold, the second F9 and Try again are not awaited by the action registry. Against a double post stand `busy`, set before those actions return, and the confirm panel, closed by the first confirm.
- **Refused posts are never repeated by the screen.** `BILL_PRICE_CHANGED`: accept first. `TAG_CHANGED_SINCE_SCAN`: the tag is read again and its line repriced and marked. `TAG_NOT_AVAILABLE`: the line is marked and can be removed. Post names only the first bad tag, so the bill is priced again to mark them all.
- **PAN.** A walk-in has no PAN field: the banner says to hold the bill, add the customer with PAN, then reopen it. Hold works with every warning.
- **Own messages.** The counter shows its messages itself, so its calls set `HANDLES_OWN_MESSAGES` (an `HttpContextToken`) and the interceptor skips the global toast and dialog. `SKIP_GLOBAL_ERROR` would also skip the sign-in token.
- **Known limit: a save that arrives after its held bill was deleted creates it again.** The key is free once its bill is gone. The same for a save still on its way when the cashier leaves the bill: the next bill has a new key, so that save can still hold the old one. The leave question says so ("This bill may still be held").
- **Known limit.** A walk-in's draft without a state is stored with the branch's state, so the "no state given" banner doesn't come back after reopening it.

### Global messages (`Ui/src/app/layout/message-host`)
- One host in the app root shows `MessageService`'s toasts and dialog. Toasts: `role="status"`, gone after 4 s; errors `role="alert"`, until closed. The same toast twice in a row is one toast. A second dialog waits for the first. Native `popover` and `<dialog>`, not Material: this is in the initial bundle.
- **Each failure is shown once.** A screen that lists the messages itself passes `{ ownMessages: true }` to `ApiService.post` (master saves, reports, sign-in, passwords). A failed load shows its reason as a toast or dialog, and the screen keeps its own "could not load" banner to explain the empty list.
- **"Already shown" is never guessed.** The interceptor marks a failure (`MessageService.markShown`) only when a toast or dialog really came up; an INLINE message never does. `ClientLogService` skips its "Application Error" dialog only for a marked failure. A failure our API did not answer is still logged.
- `INTERNAL_ERROR` says its trace id, also in the counter's "no answer" banners: a shop reads it out on the phone, and it is in the server's log.

### Branch state and prefix
- **Branches master** (`Masters > Branches`, `api/branches`, permission `branches.manage`, OWNER and ADMIN). Add and edit; `row_version` checked (D4). A branch is never deleted.
- **State.** Decides CGST + SGST or IGST. Chosen when the branch is added, read-only afterwards: the screen shows it, the API never updates it. `client create --state-code NN` sets it on the MAIN branch; creating an existing client again never changes it. `client set-branch-state --client X --branch MAIN --state-code NN` corrects it, refused once the branch has a POSTED or VOID bill (taxed for the old state), while it has held drafts (a walk-in's draft stores the branch's state as the customer's), and when it contradicts the branch's GSTIN.
- **GSTIN.** The shared format rule (`Common/Validation/Gstin`, also used for parties), and its first two digits must be the branch's state (`GSTIN_STATE_MISMATCH`).
- **Invoice prefix.** 1 to 4 capital letters, unique across branches (`INVOICE_PREFIX_EXISTS`, also caught from the unique index). Locked once the branch has a POSTED or VOID bill, or an estimate (D19), in the current financial year (`INVOICE_PREFIX_LOCKED`): one financial year's series keeps one prefix. The save locks the branch row `FOR UPDATE`; a post holds it `FOR SHARE`, so a prefix can't change under a running post.
- **Deactivation** is refused for the default branch (`BRANCH_DEFAULT_ACTIVE`), a branch with IN_STOCK tags (`BRANCH_HAS_STOCK`), held drafts (`BRANCH_HAS_DRAFTS`) or active users whose home branch it is (`BRANCH_HAS_USERS`).
- The seed gives the MAIN branch the prefix `MAIN` where it has none. The development seeder (`DevClientSeeder`, Development only) fills the default branch's missing shop details with made-up ones and a fake GSTIN of its state; test fixtures do the same (`PostgresFixture.FakeGstin`). With `DevClient:DemoData` it also loads `Database/Client/Dev/DemoData.sql` (`DevDemoData`): a second branch `MUM` (state 27), one user per role, parties, rates and IN_STOCK tags. It is not a DbUp seed, so no other client database gets it; each part skips what already exists.

### Posted bills list (`Ui/src/app/features/sales/posted-bills`, `POST api/sales/invoices/list`)
- This branch only (D2), POSTED and VOID, newest first (`invoice_date DESC, id DESC`); permission `sales.view`, so an AUDITOR can look. Route `sales/bills`, menu Sales, `Alt+P` from the counter; its own lazy chunk.
- Filters: dates (blank = today, IST, on the server; at most 366 days), bill number, customer (contains), phone (any spelling), status, tag, HUID. A number, tag or HUID names one bill, so it ignores the dates. A customer or phone with BOTH dates blank searches the last 366 days (today − 365 to today): a customer who comes back with last month's bill would otherwise get "No bills match". One blank date is still today. The sums strip shows the dates used.
- **Clear filters** (button and `Alt+C`) empties every filter and searches today from the first page; the cursor goes to the bill number.
- **Number.** Digits only = the end of the number, so `123` finds `MAIN/2627/000123`, in every financial year (both shown, newest first). More than 6 digits is refused (`INVOICE_NUMBER_TOO_LONG`, under the field): PostgreSQL's `lpad` cuts a longer text and would find another bill. Anything else must be the whole number.
- **HUID** matches the line's snapshot; a line posted before 113 has none stored and falls back to the tag's HUIDs. No `tag_huid(huid)` index: EXPLAIN showed the snapshot path can't use it, and the fallback ran as a hashed subplan once per query, with or without it.
- **Sums strip** (migration 116), over the WHOLE filter, for the chosen days:
  - **Bills and net payable**: POSTED bills of those days; **Voided** beside them: bills VOIDED on those days, whatever their own date. Pressing "Voided" sets the VOID filter, so the rows are exactly the bills counted.
  - **Received** per mode: payments of the bills of those days, including bills voided later (the money did come in that day).
  - **Given back** per mode: refunds made on those days (`refunded_on`), whatever the bill's date. **In the drawer** = received − given back, per mode. Voiding yesterday's bill today leaves yesterday's strip as it was and shows the refund today.
  - **Cash is hidden** (D21) from a role without `cash.view` whenever the chosen days hold a day that is not closed yet: the server leaves the CASH rows out of Received, Given back and In the drawer and says `cashHidden`; the screen says the cash sums come once the day is closed. Bills and net payable stay. The same queries (`DrawerSums`) make the day close's expected amount.
  - Bills, payments and refunds are added up in separate subqueries, each filtered by conditions on the bill only (EXISTS for tags and HUIDs), so a bill paid cash + UPI + card, or refunded in two modes, is counted once, and the customer/phone/number/tag/HUID filters narrow refunds too. The strip ignores the status filter. The count, the page and the sums run in ONE `REPEATABLE READ READ ONLY` transaction: a bill posted or voided meanwhile is in all of them or in none.
- **Status VOID** lists the bills voided on the chosen days (the date of the void, not of the bill; index `idx_sales_invoice_voided`), so the owner can look over any dates. A void row shows who voided it, when (IST), why, and two signals: "voided after N copies printed" (the customer may hold a paper) and "voided by the person who posted it". Posted by always stays the poster.
- **Back keeps the list.** Enter or a double click opens `sales/bill/:id`. `PostedBillsState` (root, memory only) keeps the applied filters, the grid's page, page size and sort, and the opened bill; back puts the cursor on that bill if it is still on the page, else selects nothing. An untouched date stays null ("today"), never a fixed day. The state belongs to one client, user and branch (the token's `cid`, `uid`, `bid`): sign-out, an expired session or another token drops it.

### Printing (migration 115, `POST api/sales/invoices/{id}/print`, `Ui/src/app/features/sales/bill-print`)
A POSTED or VOID bill prints as an A4 or A5 tax invoice from the browser's own print dialog. No PDF library, no new tab (it would have no access token).

**The copy count.**
- `sales.invoice_print` (`invoice_id`, `copy_no`, `printed_at`, `printed_by`), primary key (`invoice_id`, `copy_no`). No `branch_id`: the invoice has it. No audit columns or change history: it is append-only, so it is its own history (like `inventory.stock_movement`).
- Append-only twice: `REVOKE UPDATE, DELETE` from `caratflow_app` (D17; `AppRoleCheck` expects SELECT, INSERT), and a trigger that refuses UPDATE, DELETE and TRUNCATE for every login, the owner too, with SQLSTATE `CFV04` → `INVOICE_PRINT_APPEND_ONLY` (409).
- **A copy means "print opened", not "paper came out".** The server counts when it answers; it can't know whether the dialog was cancelled, the printer jammed or the answer was lost on the way back. Each of those still uses a number, so copy 1 may never have reached paper.
- **Numbering.** One transaction: the bill row is locked with the repository's `FOR UPDATE` helper (`InvoiceRepository.LockAsync`, this branch only), then `MAX(copy_no) + 1` is inserted. Two counters printing at once wait on the lock and get 1 and 2 (tested with a held lock); the primary key is the backstop. The bill is read with `ReadStoredAsync` on the same connection and transaction.
- **Refusals, before a copy is used.** Another branch or unknown id: 404. A DRAFT: `INVOICE_NOT_POSTED` (409). No `sales.bill`: 403 (an AUDITOR may view a bill, not print it). A bill posted before 113 has no seller snapshot: `INVOICE_NO_SELLER_DETAILS` (422), because a tax invoice can't be printed with today's shop details.
- **The answer** is the copy number, the stored bill, the GST summary per HSN and rate (CGST %, SGST %, IGST %), and the column sums of the lines. Both are grouped and added on the server: the browser does no money maths, not even sums.

**The page.**
- Only what the bill stored: the seller snapshot, the customer snapshot, the line snapshots (item, purity, HUIDs), the stored amounts. No join to today's branch, category or party. State names come from the `GST_STATE_NN` texts. **PAN is never printed** (D7; the print response leaves it out).
- **SAMPLE.** While `tax_rule_version` is missing, empty or contains `assumed`, every page carries "SAMPLE - NOT A TAX INVOICE": the GST rules are not confirmed by a CA (see "What a CA answer changes").
- **Copy mark.** Copy 1 says "Original for recipient", later copies "Reprint, copy N".
- **VOID.** A band "VOID - THIS BILL WAS CANCELLED" on every page, and an outlined "VOID" (SVG text, a grey stroke, no fill) behind the first and the last page. Never a background: browsers drop backgrounds by default.
- **Amount in words** (Indian style: crore, lakh, thousand) from the exact two-decimal text of net payable. A JSON number loses the trailing zero (1234.50 arrives as 1234.5), so the text is first brought to exactly two decimals with `Decimal`; more than two decimals is refused. English only, an exception to the `msg` rule: Hindi and Gujarati number words are their own grammar, to be done with the languages.
- Hallmarking charge: not on the page yet. A comment in the template marks its place; nothing is invented until the bill stores it.

**How it prints.**
- The `BillPrint` component (its own lazy chunk) is rendered with `createComponent` into a host directly under `<body>`. `body.cf-printing` and the print CSS hide everything else, `window.print()` opens the dialog, and the host goes away on `afterprint` (or after a 1 s timer, for a browser that never fires it).
- `@page` A4 portrait or A5 landscape (named pages), chosen at the counter and remembered per browser (`localStorage`).
- One outer table: its header holds the SAMPLE/VOID band, so the band repeats on every page. Chrome does not repeat a `position: fixed` element on every page, and clips what overflows a repeated header, so neither carries the band or the watermark. Chrome also stops repeating a header taller than about a quarter of the page, so the band is one compact box even with both marks.
- The line table's header repeats; a piece (two rows) never splits; the GST summary, totals, old gold and signatures stay together.
- Page numbers and the bill number sit in the `@page` margin boxes (`counter(page)` / `counter(pages)`), read from CSS variables set on `<html>`.
- Black on white, no backgrounds: checked as real PDFs from headless Chrome with background graphics off (A4 and A5; 1, 12 and 40 pieces; long names; two HUIDs; IGST; old gold; SAMPLE with VOID; amounts up to 99,99,999.99).

**At the counter.**
- A Print button and the A4/A5 choice in the posted panel, and `Ctrl+P` (a ScreenAction). It never prints by itself after a post.
- `Ctrl+P` never prints the screen. On a draft: "Post the bill first". While a post or a void runs or has no answer: wait (which copy, POSTED or VOID, is not known yet). Without `sales.bill`: not allowed. The browser menu's own Print on the counter prints one line, "Use the Print button on a posted bill.", never the screen or an empty page.
- One print at a time. No answer: say so, print nothing; the cashier retries (and may use a copy number for it, see above). The cursor goes back where it was, so `Alt+N` works.

**Rule 46 (CGST Rules) → field**, letters as in the rule:

| Rule 46 | Particular | Printed from |
|---|---|---|
| (a) | supplier: name, address, GSTIN | seller snapshot (113) |
| (b) | serial number, max 16 characters, unique per financial year | `invoice_no` (`PPPP/YYYY/NNNNNN` is at most 16) |
| (c) | date of issue | `invoice_date` |
| (d) | registered recipient: name, address, GSTIN | customer snapshot |
| (e) | unregistered recipient, taxable value ₹50,000 or more: name, address, delivery address, state name and code | customer snapshot and state; delivery address see (o) |
| (f) | the same below ₹50,000, if the recipient asks | printed when stored |
| (g) | HSN code | line `hsn_code` |
| (h) | description | item name, purity, HUIDs, tag |
| (i) | quantity and unit (UQC) | "1 pc" per piece, weights in grams |
| (j) | total value | invoice total |
| (k) | taxable value after discount | line and header taxable value |
| (l) | rate of tax | GST summary % |
| (m) | amount of tax | GST summary and totals |
| (n) | place of supply with the state name (inter-State) | always printed |
| (o) | delivery address, where different from the place of supply | **not stored**: a counter sale is handed over at the shop |
| (p) | tax payable on reverse charge | "No" (a retail sale never is) |
| (q) | signature of the supplier or authorised representative | signature line, signed by hand |
| (r), (s) | e-invoice QR code / declaration (rule 48(4)) | not printed: below the e-invoice turnover limit; see questions |

**Questions for the jeweller and the CA.**
1. After a paper jam or a cancelled dialog, the customer's only paper says "Reprint, copy 2". Is that acceptable, or should the first paper that actually came out say "Original for recipient" (which only a person can confirm)?
2. Rule 48 asks for goods invoices in triplicate (original for recipient, duplicate for transporter, triplicate for supplier). For a counter sale with no transporter, is one original plus the stored bill enough?
3. Unregistered buyer at ₹50,000 or more: may the customer's address stand in for the delivery address (e), (o)?
4. Is any shop above the e-invoice turnover limit, so that (r) or the (s) declaration is needed?
5. Should the hallmarking charge be a separate line on the bill, and at which GST rate?

### Release note (migration 113)
After this release **posting stops at every branch whose shop details are incomplete**, with `SHOP_DETAILS_MISSING`. Before updating a shop, the owner (or an admin) completes each branch under Masters > Branches: legal name, address, GSTIN of the branch's state, invoice prefix (City, PIN code, phone and BIS licence are printed when given). Drafts can still be priced and held meanwhile; the counter shows the missing details as a warning. Bills posted before 113 keep no seller snapshot.

### The check at COMMIT
It fails outside every repository; `GlobalExceptionHandler` maps it to these codes (tested through the endpoint). A deferred trigger sees the final rows of a POSTED bill:

| SQLSTATE | Code | HTTP | Refused |
|---|---|---|---|
| `CFV01` | `INVOICE_TOTALS_MISMATCH` | 422 | header totals differ from the lines, old gold or payments |
| `CFV02` | `INVOICE_INCOMPLETE` | 422 | no lines, overpaid, or an unpaid balance without a party |
| `CFV03` | `INVOICE_TAG_NOT_CLAIMED` | 409 | a line's tag was not claimed by this invoice with the same weights |

`CFV03` compares weights only. A making charge or stone rate changed after the scan is caught by the claim's `row_version` check. The database does not compare a line's making with the tag's: whether the counter may negotiate making is an open jeweller question.

### Void (migration 116, `POST api/sales/invoices/{id}/void`, `InvoiceVoidService`)
A wrong posted bill stays, marked VOID with who, when and why; its pieces go back to stock; the money handed back is recorded. The number stays used. No edit and no undo of a void; a correction is a new bill (a credit note once it exists).

**Who.** `sales.void`: OWNER, ADMIN, MANAGER, CASHIER, never AUDITOR; this branch only (another branch's bill: 404). The database checks too: sales.invoice's D6 guard takes the allowed roles as a trigger argument (`'{OWNER,ADMIN,MANAGER,CASHIER}'`) and still requires an active user with one of them (`CFP04 VOID_ROLE_NOT_ALLOWED`, 403). Every other document keeps its argument-less trigger, i.e. OWNER only (`CFP03`). **Safe fallback**: running `core.attach_posted_guard('sales.invoice')` again re-creates the trigger without the argument, so bills fall back to owner-only (tested). `documents.void` and `DocumentRepository` are not used for bills: the generic endpoint would void a bill without its refunds and stock.

**The request.** `rowVersion`, `reason` (required, at most 500), `refunds` (`mode`, `amount` > 0, `reference`; at most 20 rows; UPI, BANK and CHEQUE need their own reference, as payments do), `oldGoldReturned`. One transaction:
1. Lock the bill `FOR UPDATE`. A bill already VOID → the repeat rule below. Not POSTED → `INVOICE_VOID_NOT_POSTED` (409); another version → `CONCURRENCY_CONFLICT`.
2. The refunds must add up to `paid_total` exactly, to the paisa, in any modes (`VOID_REFUND_MISMATCH`, 422, at `refunds`). A bill that took old gold needs `oldGoldReturned` (`VOID_OLD_GOLD_NOT_CONFIRMED`, at `oldGoldReturned`): the cashier confirms the old gold went back to the customer, and the bill keeps that (`void_old_gold_returned`). A bill paid only with old gold has no refund rows.
3. A returning piece's HUID already on another IN_STOCK tag (a new tag may carry it by now) → `VOID_HUID_IN_STOCK` naming the HUID and the tag (another branch: `VOID_HUID_IN_STOCK_OTHER_BRANCH`), and nothing changes. The unique index is the final word; its violation is reported the same way.
4. Status VOID (the guard sets `voided_at`/`voided_by` from the session), the refund rows with `refunded_on` = today in India (TimeProvider, read once: 20:00 UTC is the next Indian day, tested), then the tags in ascending id order: SOLD → IN_STOCK, each with a `SALE_VOID` stock movement naming the bill.

**A repeat never refunds twice.** The bill already VOID: if the stored void is ours (same user, reason, refunds in order, old gold), the answer is the stored void with `alreadyVoided = true`, so a lost answer can be repeated safely. Anything else is a stop, never a success: `INVOICE_ALREADY_VOIDED` (409) "Already cancelled by X at T. Refund recorded: …. Do not give money back again." (tested both).

**What the database enforces** (as `caratflow_app`; tested):

| SQLSTATE | Code | Refused |
|---|---|---|
| `CFP04` | `VOID_ROLE_NOT_ALLOWED` (403) | a void of a bill by a role not in the trigger argument |
| `CFV05` | `INVOICE_REFUND_APPEND_ONLY` (409) | UPDATE, DELETE or TRUNCATE of a refund (the app also has no UPDATE/DELETE right) |
| `CFV06` | `INVOICE_REFUND_NOT_IN_VOID` (409) | a refund row outside the transaction that voids its bill (the bill's `xmin` must be ours): under a POSTED bill, or added later to a VOID one |
| `CFV07` | `INVOICE_VOID_INCOMPLETE` (422) | at COMMIT: refunds ≠ `paid_total`, old gold not confirmed, or a piece not IN_STOCK with its `SALE_VOID` movement |
| `CFS01` | `TAG_NOT_EDITABLE` | SOLD → IN_STOCK unless the tag's LATEST sale is a VOID bill, and then only the status (and audit columns) may change. REMOVED stays final. A piece resold on a new bill can't be taken back by voiding the old one again. |

**The counter.** A Void button on a posted bill (only with `sales.void`) and **F4**, a key no browser owns (F3 finds, F5 reloads, F7 is caret browsing, Alt+V is Firefox's View menu). It opens a panel, not a browser dialog: the reason first; the refunds filled from the payments (same mode and amount, an EMPTY reference: the refund has its own), editable, any mode; the old-gold confirmation. **Confirm is a second F4**, and only a fresh press (`releaseFirst`, cf-ui-design.md section 7: holding F4, even where repeats lose their flag, never opens and confirms in one go); Enter never confirms; Esc goes back. Two warnings never block: a bill of an earlier month ("its GST may already be filed, ask your CA") and more cash back than was paid in cash. A refusal stays in the panel at its field. A lost answer closes the panel and says so; Alt+R sends the very same void again, and printing waits until it is answered. Done: VOID large and red, with who, when (IST), why and the refunds; Ctrl+P prints the VOID copy.

**Change history.** Every void is in it: `sales.invoice` (status, reason, `voided_at`/`voided_by`, old gold), `sales.invoice_refund` (each refund), `inventory.tag` (the status back), plus the append-only stock movements. The report's table filter offers "Bills" and "Bill refunds". The owner sees voids over any dates through the list's VOID filter (by the date of the void).

**What can still let a void go unseen.** Nobody is alerted: the owner sees a void only by looking (the strip's "Voided" count, the VOID filter, the two signals). The refund mode and the old-gold confirmation are taken on trust: a cashier could void a cash bill after the customer left, record a CASH refund and keep the cash; the drawer then balances. The signals ("voided by the person who posted it", "after N copies printed": the customer took a paper) point at exactly that case, but don't stop it. A voided piece is back IN_STOCK even if it physically left with the customer: only a stock count finds that. The owner database login can disable triggers (as everywhere, D17).

**Known limits.** `voided_at` is the database clock, `refunded_on` the API's (read once): around IST midnight, or with a test clock, the void's day and the refund's day can differ. A print that took the bill's lock before the void counts as a copy before it. Voiding an earlier month's bill only warns: GSTR-1 for that month may be filed, and the correction route (credit note) does not exist yet.

## D19 in detail: estimates (migration 118)

A price given to a customer without selling. It can be printed, found again and turned into a bill. API `Sales/Estimates` (`api/sales/estimates`), screens `Ui/src/app/features/sales/estimate` and `estimates`, and the billing counter itself.

### What it is
- **Tables**: `sales.estimate`, `estimate_line`, `estimate_old_gold`, `estimate_number_series`. An estimate stores what was shown: shop name, address and phone, customer, item names, HUIDs, weights, rates, making, stones, discounts, tax and totals. Renaming the shop later changes no estimate.
- **Never changed or deleted.** The app has SELECT and INSERT only, `sales.guard_estimate()` refuses UPDATE and DELETE for every login (`ESTIMATE_APPEND_ONLY`), lines are accepted only in the transaction that made the header, and a deferred check at COMMIT refuses totals that don't match the lines (`ESTIMATE_INCOMPLETE`). A changed offer is a new estimate. It is its own history, so no change-history trigger (D15).
- **No paid amount** anywhere: no column, no request field, no line on the paper. Payments typed on the counter are left out, and the estimate's page says how much.
- **Number** `PPPP/EYYYY/NNNNNN` (`MAIN/E2627/000123`), its own series per branch and financial year, never mixed with bill numbers. The branch prefix is therefore locked by the first estimate of the year too.
- **Shop details**: needs the prefix, a name and the address, not the GSTIN (`ESTIMATE_SHOP_DETAILS_MISSING` names only what an estimate needs). PAN, cash and buyer-detail rules never refuse one; the page says "the bill for this will need a PAN".
- **Valid until**: the estimate's Indian date plus the client setting `estimate_valid_days` (0 to 30, default 0 = the same day). Set with `client set-estimate-days --client X --days N`; a missing or broken value counts as 0.

### Price and save
- Priced only by `InvoicePricer`, inside the saving transaction, with the branch row locked `FOR SHARE` as at a post. The counter sends the totals it showed; if the server's differ, nothing is saved (`ESTIMATE_PRICE_CHANGED`), because the customer has seen the other price.
- It claims no tag: the pieces stay IN_STOCK and anyone can sell them. Two estimates may hold the same piece.
- **Save key**, required and unique: a repeat after a lost answer gets the estimate already saved.
- **From a held bill**: the bill stays as it was last held, because the customer may still buy and the hold is somebody's work. `source_invoice_id` has no foreign key on purpose: drafts are deleted for good, a key would refuse that, and `ON DELETE SET NULL` is an UPDATE the guard refuses.

### Status
Worked out in one place (`EstimateStatus`), in one statement, never stored: **Sold** (every piece is on a POSTED bill made from it, or on the held bill it came from), **Part sold** (some are; stays so after its date), **Expired**, **Open**. A void bill is no sale. A piece sold to someone else is not this estimate's sale.

### Turning it into a bill
- `Alt+I` on the estimate opens `sales/bill/new?estimate=42`. Not F9: F9 posts on the counter, so a quick second press would go on into the post. Nothing is written until Hold or F9.
- `GET {id}/for-bill` gives the pieces still in stock at their versions now, customer, discounts and old gold; the counter prices them at today's rate like scanned ones. The banner shows old and new total, each piece left out (sold, with the bill number; removed; in another branch), each changed piece, the past date, an inactive customer account, and earlier bills.
- `sales.invoice.estimate_id` is set by the first save only. The server checks on save and on post that the estimate is in this branch. In the counter the link belongs to one bill: next bill, a held bill, or a post drops it, and `?estimate=` with it.
- **Two bills from one estimate** are allowed (a customer may take one piece now, one later). A piece can't be sold twice: the tag claim decides, and the second bill leaves it out by name. Old gold is offered only until a POSTED bill of the estimate took some. **Remaining gap**: if both bills are opened before either is posted, both can carry the same old gold. The counter names held bills of the estimate; the server does not refuse the second.

### Print
The bill's own page (`BillPrint`) with `estimate` set: "ESTIMATE - NOT A BILL" and the last day in the band that repeats on every page. No "Tax invoice", invoice number, copy count, payment, PAN, GSTIN, BIS licence or signature. The old-gold table says the gold is not taken yet, so the paper is no receipt for it. The totals say the final price follows the rate on the day of the bill. Copies are not counted.

### Honest use: what still lets a sale go unseen
The owner can filter the list by **Pieces never billed** (at least one piece on no POSTED bill, this estimate's or any other; the last 366 days when no date is given). The "Check" column names pieces removed from stock. What this does not catch:
- The piece leaves the shop but its tag stays IN_STOCK. The estimate only looks unsold. Only a stock count finds it (D20): the missing piece is then listed with this estimate beside it. Until somebody counts, this is the biggest gap.
- No estimate is made at all, or a held bill is used to show the price and then deleted (`sales.invoice` history keeps the deletion, but nobody is alerted).
- The bill is made for less than was paid, for example with a discount.
- Another piece, or one that was never tagged, is handed over.
- No phone number was taken, so nobody can call the customer and ask. Name and phone are optional; the field hint says why to ask.

### Rights
`sales.view`: list and open. `sales.bill`: save, print, turn into a bill. This branch only; another branch's estimate is a 404.

### Open legal question
How long may the name, phone and address of someone who did **not** buy be kept (Digital Personal Data Protection Act, 2023)? Today: for good, as decided. The guard is written so that a later migration can allow blanking only `cust_name`, `cust_phone` and `cust_address` (`v_blankable`). Ask a lawyer before the first real client has a year of estimates.

## D20 in detail: stock counts (migration 119)

Staff scan every piece in the shop; CaratFlow says what is missing and what should not be there. API `Inventory/Counts` (`api/stock/counts`), screens `Ui/src/app/features/stock/count`.

### Tables
| Table (`inventory.`) | Holds |
|---|---|
| `stock_count` | branch, optional category, status OPEN → CLOSED or CANCELLED (once), who and when, cancel reason. Its id is the count's number |
| `stock_count_start` | every piece in stock at the start, with the id of its latest movement |
| `stock_count_scan` | every scan: text as read, code, tag if known, the answer given, repeat, typed, who, when |
| `stock_count_piece` | the result: one row per piece or unknown code, with names and weights copied, and how often its label had been printed by then (D26) |

- **One open count per branch** (partial unique index, so two people starting at once can't both succeed). Any number of people and PCs scan into it. With two open counts, "which one does this scan belong to?" would be a daily mistake.
- **Guards, for every login**: an ended count never changes and no count is deleted (`CFS06`); a scan only while OPEN (`CFS07`); scans, start list and result are never changed (`CFS08`); start and result rows are written only by the transaction that starts or ends the count (`CFS09`). Rights: see D17.

### Scanning
- **One request per scan with a random `scan_key`.** The same key again answers what was stored, also after the count was closed. So a lost answer is simply sent again and never counts twice.
- **The same piece counts once** (unique index on count and code). A second scan, also at the same moment on another PC, is stored as a repeat and says who counted it and when.
- Codes lose control characters and blanks around them and are upper-cased before that index: `rg00042` and `RG00042` are one piece. A text longer than a tag number is "unknown" and is cut for storing; it is never an error.
- Answers: found, sold (with the bill), removed (with the reason), other branch (only the code, D16), other category, unknown; and "already counted". **An answer is only what was true at that moment**; the result is worked out from the piece at closing. A piece answered "sold" whose bill is voided later is found, without a second scan.
- The tag is found by `tag_no = code`, which uses its unique index. The counter's `tags/by-no` and the bills list's tag filter do the same: tag numbers are stored in capitals (category prefix `^[A-Z]{1,6}$` plus digits, never changed), so they compare `tag_no = upper(input)` and lower-case input still works (`StockTests`: EXPLAIN shows `tag_tag_no_key`).
- **Text in the scan box is never ignored** (cf-ui-design.md section 6b), because an ignored number would come out as missing. Enter, Tab, Add and leaving the box send it; Esc empties the box. Tab with text stays in the box, since some scanners end with Tab. When only the window loses the focus, the text stays.
- **Leaving the screen** sends the text and waits for the answers. Without them it asks, because kept scans are only sent while this page is open.
- **Lost connection**: every waiting scan is kept in the browser's storage under the person who made it, sent again by itself or with Alt+R, and survives a refresh. Someone else who signs in on that PC is told that scans wait. If the count ends first, the screen lists the codes that were not counted.

### What is expected
The moment is the start. A piece has **moved** when its latest movement id differs from the one in the start list. The start list and the result use the same SQL for "latest movement" (`StockCountSql.LatestMovement`), which leaves out ADJUST: a corrected weight is not a move. Movement ids are used instead of times because `created_at` is when a transaction began, not when it committed; every stock change locks the tag before it writes its movement, so the ids of one piece are always in order.

**Expected = found + missing.** "To check" = in stock and not scanned, but it came or moved during the count. "Left" = it went during the count.

| Case | Not scanned | Scanned |
|---|---|---|
| In stock, never moved | **Missing** | Found |
| Sold during the count | Left (sold, bill no.) | Before the sale: Left. After: Unexpected (sold) |
| Sold before the start | not listed | Unexpected (sold) |
| Sold before, voided during | To check | Found |
| Sold and voided during | To check | Found, marked |
| New piece, or moved in from another branch | To check | Found |
| Moved out during | Left (moved) | Before: Left. After: Unexpected (other branch) |
| Moved out and back | To check | Found, marked |
| Removed during | Left (removed, reason) | Before: Left. After: Unexpected (removed) |
| Sent back to its supplier during (D27) | Left (sent back, return no.) | Before: Left. After: Unexpected (sent back) |
| Sent back before, that return taken back during | To check | Found |
| Category changed out of the count | **Missing**: the category at the start decides | Found |
| Category changed into the count | To check | Found |
| Weight corrected | Missing | Found, with the weight at closing |
| Sale running at the start, committed after | Left (sold) | As "sold during" |
| Sale committed just after closing | Missing; the page adds "since the count: sold, bill no." | Found |
| Other category, other branch, unknown code | not listed | Unexpected |

- A scan sends how long it waited on its PC. If the piece was sold in that time, it counts as read before the sale.
- A sold piece still in the shop is normal when the customer collects it later: the text asks "Not collected yet?".

### Closing
- One transaction, which **must stay READ COMMITTED**: lock the count FOR UPDATE, set the status, then one `INSERT .. SELECT` for the whole result. Under READ COMMITTED each statement gets its own snapshot, so the result is worked out after the wait for the lock and holds the scans that committed meanwhile. Under REPEATABLE READ the snapshot would be older than the lock and lose them.
- **Closing or cancelling takes a fresh F9** (`releaseFirst`, cf-ui-design.md section 7): a held F9 asks once and never confirms.
- **F9 with text in the box only sends it**, also when the closing question is open. It waits for the answer and says "RG00042 was added. Press F9 again". The question then has to be asked afresh. Alt+X sends the text first, then asks for the reason.
- Scans lock the count FOR SHARE. A scan that arrives while closing still **waits** shares that lock and counts; one that arrives while closing **writes** waits and is refused. Never lost silently.
- No tag is locked: closing and selling never wait for each other. Two people closing at once: the second gets the stored result.
- **It changes no stock.** A missing piece is removed later by hand on its own page, with a reason. "Open piece" fills in `Missing at stock count 12 (24/12/2026)`. REMOVED is final, so search first.
- Cancelling needs a reason and stores the result too; otherwise a count that looks bad could be cancelled without a trace.
- Totals per purity are sums of the stored rows and are not stored themselves. Unknown codes and other branches' pieces count as pieces without weight.
- Each missing piece shows its last movement (who, when, bill, reason) and the estimates that never became a bill for it (D19).
- A count still open on the next Indian day shows a warning: the more happens during a count, the more pieces are only "to check".

### Rights
Table in D14. This branch only; another branch's count is a 404. While a count is open, the server sends expected, missing and pieces only with `stock.countManage`: an AUDITOR sees that it is running, a cashier how many were scanned. No answer contains a cost price. The scanning screen needs no list and no number, so a cashier opens it straight from the menu.

### How a loss can still be hidden
| Trick | What we do |
|---|---|
| Scan a loose tag, or a photo of a barcode | **Not detectable.** Weigh a few pieces at random; two people per tray |
| Type numbers read from the stock list | The result marks pieces that nobody read with a scanner ("typed"). **Known gap, left on purpose**: every role sees the stock list and its totals, also during a count, because the counter needs it |
| Sell and void, move out and back, or remove during the count | Shown under To check or Left with who did it, or marked "moved" when found |
| Print a second label, sell the piece without a bill and scan the label | The group "Found, label printed again" (Alt+8, D26) lists found pieces with two or more labels. A second label is often normal, so the list says where to look, not who did wrong |
| Lend a piece between branches | Count all branches at the same time |
| Someone who may close reads the missing list and types those codes | Typed mark, with name and time |
| Send made-up requests | Not detectable; name and time remain |

"Typed" is judged by the browser from the speed of the keys (40 ms apart or slower) or a paste. It is a mark, never a refusal: a slow wireless scanner may be marked by mistake. When one scan of a piece, by anyone, came from a scanner, the mark goes away.

**The server can't see scans that wait on a PC without a connection.** Before closing, the screen shows each person's last scan and asks to check that every PC has 0 waiting.

## D21 in detail: day close (migration 120)

At the end of the day the shop counts its cash, and CaratFlow says whether it is right. Server: `Api/CaratFlow.Api/Cash` (`api/cash`). Screens: `Ui/src/app/features/cash` (menu Cash: Close the day, Cash in and out, Closed days).

### Tables (schema `cash`, all append-only)
- `cash.movement`: cash without a bill. IN or OUT, amount > 0, kind, note, who, when (`clock_timestamp()`), business day (the IST day of the write, set by the server). Kinds: `OPENING` (IN, only until the branch's first closing), `ADDED` (IN: from the safe, change from the bank; note required), `EXPENSE` (OUT, note required), `BANK` and `OWNER` (OUT), `OTHER` (either way, note required). A correction names the entry it corrects (`corrects_id`, UNIQUE: once only), has the opposite direction, the same kind and amount, and a note; a correction is never corrected, and money taken out at a closing is never corrected. `closing_id` marks the money taken out AT a closing (BANK/OWNER OUT): written only in the closing's own transaction (xmin check, CFC04), and a deferred check makes them add up to the closing's `taken_out`.
- `cash.count`: one row per count. Notes 500/200/100/50/20/10 (whole numbers 0..100000), coins (₹, 2 decimals), `counted` (generated from them), and the snapshot taken in the same statement: `opening`, `late`, `bills_cash`, `refunds_cash`, `other_in`, `other_out`, `expected` (a CHECK says it equals the formula), `difference` (generated: counted − expected), the rows it saw (`bills_seen`, `refunds_seen`, `entries_seen`), card/UPI/bank/cheque sums of the day and the slip totals typed by the counter. `count_no` per branch and day; `prev_closing_id` and `from_day` fix the range.
- `cash.closing`: one per branch and day (UNIQUE), names its count (UNIQUE), the reason, `taken_out` and `carried_forward` (= counted − taken out, set by the guard, never by the API).
- Guards (CFC01..CFC08, mapped in `PostgresErrorMap`): no UPDATE, DELETE or TRUNCATE for anybody (owner login too); an active user; BANK/OWNER only for OWNER/ADMIN/MANAGER; the correction rules; OPENING after the first closing refused ("the opening money comes from yesterday's count"); a count only after the last closing, with the right `prev_closing_id` and `from_day`; a closing only of the latest count of its day with the same previous closing; a reason when |difference| > the shop setting. The app login has only SELECT, INSERT (D17); the trigger functions are not executable by PUBLIC. Change history (D15) on all three.

### The expected amount
`expected = opening + late + cash on bills − cash given back + cash receipts in − out (D24) − cash to suppliers + taken back + cash back from suppliers (D27) + other cash in − cash out`, for the closing's range `from_day..day`:
- **Opening** = the previous closing's `carried_forward` (what was counted, less what was taken to the bank or by the owner). Before the first closing: 0, and the opening money is an `OPENING` entry (it is "other cash in").
- **Cash on bills / given back** come from `DrawerSums`, the SAME queries as the bills list's "In the drawer" strip (D18): payments of the bills dated in the range (also bills voided later: the money did come in), refunds made in the range. Never a second copy. A test compares the count with the strip.
- **Other cash in / out**: entries of the range, without the rows taken out at a closing (the closing already took those off what it carried forward).
- **Late cash**: the previous closing's days summed again NOW, minus what its count stored. That is everything dated a day that was already counted (a bill after an early closing, a void, an entry). Closing rows are left out here too, so money taken to the bank at a closing is never counted twice. It is final once that day is over, because every date is the day of the write.
- **UPI, card, bank, cheque**: the day's sums (received − given back) beside a box for the slip's total; the difference is shown. No bank connection.

### Which days may be closed
- Never a future day, never a day on or before the branch's last closing (`CASH_DAY_CLOSED`, 409).
- From the screen, only today or yesterday (`CASH_DAY_NOT_CLOSABLE`); the screen offers the other one with Alt+Y.
- A closing covers every day since the last one: `from_day = last closing + 1` (the first closing: the branch's first cash entry, else the day itself). A range of several days says so before counting ("covers several days").
- A day can be closed only once, so closing too early hurts. When today is closed while the shop may still sell, the screen says "Bills after this are counted tomorrow"; closing yesterday says how many cash bills of today are not in it.

### Cases
| Case | What happens |
|---|---|
| Today a bill of yesterday is voided, cash given back | The refund is dated today: today's "given back". Yesterday's stored count stays as it was |
| A void (or a bill, or an entry) after today was closed | Dated today, which is closed: late cash in the next closing, shown on its own line |
| A bill posted while somebody counts | Posting holds the branch row FOR SHARE, the count takes it FOR NO KEY UPDATE: the bill is either in the count's snapshot or comes after it. After it, it is named before closing ("since this count: N cash bills") with the advice to count again; F9 again closes anyway and the bill is late cash next time |
| An entry between the last count and the closing | The same: named before closing, marked "entered after the first count", late cash in the next closing (tested) |
| A bill at 23:59 IST and one at 00:01 IST | Two business days (the IST date given at posting). 20:00 UTC is already 01:30 IST of the next day (tested) |
| A day nobody closed | The next closing covers it (several days, said before counting). It can no longer be closed on its own |
| Two people close at once | The branch lock makes them wait for each other; the second gets "closed by X at T. Do not take out or bank the money again" |
| The answer is lost | The screen sends the same key again (Alt+R): `count_key`, `close_key`, `entry_key` are UNIQUE, a repeat returns the stored row |
| Somebody counted again before the closing | Only the latest count closes the day; the screen shows that count |
| A supplier is paid in cash (D27) | Leaves the drawer: its own part of the expected amount, its own "seen" count, late cash after a closing. Payments by UPI, bank or cheque change nothing here |
| A supplier gives money back in cash (D27 step 3) | Comes into the drawer as `suppliers_in`, with its own "seen" count; late cash after a closing |

**Cash that moves after a day is closed** is never lost and never changes the closed day: it is dated today (or the closed today) and turns up as late cash in the next closing.

### Locking and one snapshot
Counts and closings lock the branch row FOR NO KEY UPDATE; entries and bill posting take FOR SHARE. The transaction is READ COMMITTED, so the one `INSERT .. SELECT` that writes the count after the lock is its snapshot: everything committed before the lock was granted is in it, nothing after. The closing does not add up again: it uses its count. The marks "entered after the first count" and "after the closing" compare `clock_timestamp()` values taken under that lock, so their order is the commit order.

### The blind count
- The request carries notes, coins and slips only; the browser has no expected amount before the answer (Vitest: nothing is sent or shown before, and after a lost answer).
- After the answer the difference is shown and stored. Counting again (Alt+N) is a second count, never instead of the first: the owner sees every count, and the days list and the print show the FIRST count's difference whenever there was more than one.
- A difference above the shop setting `cash_difference_limit` (₹100 by default; `client set-cash-limit --client X --amount N`, 0..100000) needs a reason. A broken setting counts as 0.
- Every cash entry or correction made after count #1 and before the closing is marked "entered after the first count", with who and when, in the answer, the days list and the print. Never refused.

### What a dishonest cashier could still do
| Trick | What we do |
|---|---|
| Type any numbers to see the expected amount, then count again "right" | Both counts stay; the first difference is shown to the owner. **Not prevented** |
| Open the screen after somebody else counted | The latest count of the day is shown with its expected amount (it was sent already). Two people at closing |
| Add up single bills, or remember the cash taken | Works: the bills list hides only the cash SUMS (from roles without `cash.view`, whenever the days hold one not closed), and every bill and its payments stay visible |
| Work the cash out from the strip's other sums | Not possible: with the cash hidden the server also leaves out net payable (net payable minus card, UPI, bank and cheque IS the cash); the strip shows "Shown once the day is closed" there. What stays (bill count, voided count, the other modes received, given back and in the drawer) does not give it: `InvoiceListTests` checks that no amount in a cashier's sums, nor one minus any of the others, equals the cash |
| Take cash for a sale and never bill it | Not seen by the day close: the drawer is right. The stock count (D20) finds the missing piece |
| Record a made-up expense and pocket the money | Shown with name, note and time; a correction is shown beside the entry it corrects |
| Type a wrong card or UPI slip total | Only a difference is shown; no bank connection. Check the slips |
| Close early when short, hoping the evening's bills cover it | They go to the next closing as late cash, on their own line |
| Send made-up requests | Not detectable; name and time remain |

### Rights
Table in D14. This branch only; another branch's day or count is a 404. A cashier lists only today's and yesterday's entries; the days list and a day's page need `cash.view`.

### One drawer per branch
Enough for now. Several drawers would need: a `drawer_id` on payments and refunds (the counter knows its drawer), on entries, counts and closings; per-drawer opening and carried-forward; UNIQUE (branch, drawer, day); the lock on the drawer row instead of the branch; the bills list's strip per drawer; a move between drawers as two linked entries; and a branch view that adds the drawers up.

### Known limits
- The business day is the server's IST date at the moment of the write; a bill begun before midnight and posted after belongs to the new day.
- The bills list hides cash only from its sums (the CASH rows and net payable); anything that adds up bills (an export, a report) must do the same. Checked for what a cashier can open today: reports (rate history averages rates, change history has no totals), the estimates list (no sums), the closing screen (no expected amount before the count) and cash entries (today's and yesterday's entries, no bill money). None adds up a day's bills.

## D22 in detail: the old gold book (migration 130)

A bill that takes old gold used to be the last anybody heard of that gold. Now each line of old gold on a posted bill is a packet with a number (`MAIN/2627/000123-1`: the bill's number and the line), and a second person weighs it before it goes into the safe. Server: `Api/CaratFlow.Api/OldGold` (`api/old-gold`). Screens: `Ui/src/app/features/old-gold` (menu Stock: Weigh old gold, Old gold book).

### Tables (schema `oldgold`)
- `lot`: the packet, with the bill line's figures copied, who took it, and `place`: COUNTER, SAFE, MISSING, RETURNED.
- `lot_check`: one weighing or "not found": what was typed, and what the database made of it (fine weight, differences, whether a reason is needed). `check_key` makes a repeat after a lost answer harmless.
- `lot_note`: the reason for a difference, given after it was shown; at most one per weighing.
- `lot_move`: every change of place.

### Who writes what
The app login may only read packets and moves, and add weighings and reasons. Packets and moves are written by SECURITY DEFINER triggers: functions that run with their owner's rights, as the change history does (D15). A weighing's results are worked out in its BEFORE trigger from the locked packet; whatever a statement sends for them is overwritten.
- Posting: a deferred trigger on `sales.invoice` makes the packets at COMMIT, in the bill's own transaction. So the previous API version makes them too, and no code path can forget them.
- Voiding: a trigger gives the packets back, or refuses the void.

### Why 130 and not 122
122 was reserved before 123 to 129 existed. A new database would run 122 before them, an existing one after them: one script, two different databases. New scripts take a number above the highest one on main.

### Blind
`GET waiting` has the number, metal, day and taker, and no weight, touch, value or description (`OldGoldTests` pins the field names). The bill's figures come only with the answer to a stored weighing. Known limit: everyone who bills can open the bill itself.

### Rules
| Case | What happens |
|---|---|
| One's own packet | Refused (CFG03), except for the OWNER, marked "same person" |
| A packet already in the safe | A cashier is told somebody was first (CFG07); OWNER, ADMIN, MANAGER may weigh again. Both weighings stay, and the book shows the first difference |
| Difference above `old_gold_difference_limit` (₹500; `client set-old-gold-limit --client X --amount N`), or not found | A reason is asked for. Without one it stays marked in the book |
| Void, packet at the counter | Given back, as before |
| Void, packet in the safe | OWNER, ADMIN, MANAGER only (CFG06) |
| Void, packet missing | Refused (CFG05) until somebody finds and weighs it |
| Weighing and void at the same moment | The packet's row lock puts one after the other |
| Closing the day | The packets nobody weighed are named. It never stops the closing |

Locks: a post or a void holds the bill and then its packets by id; a weighing holds one packet and no bill.

### Evening summary (D23, content version 3)
Needs attention: packets not handed over (how many, the oldest) and packets still missing, every evening until somebody acts; each weighing above the limit and each packet not found, once, with who took it and who weighed it. The typed reason is not stored in the summary.

### Known limits
- It works only if the second weighing is done. Two people together can still cheat; melting shows it as too little fine gold (step 2, below).
- A packet taken out of the safe is noticed only when somebody looks for it. Counting the safe is not built.
- Bills posted before migration 130 get packets too, at the counter.

### Step 2: out of the safe (migration 131)
Screens: Send old gold out, Old gold sent out, one batch with its result, and "Take out of the safe" in the book. Permission `oldGold.send`: OWNER, ADMIN, MANAGER. AUDITOR looks. The triggers check the same roles again.

- `batch`: packets of ONE metal that go to one party together, number `MAIN/OG/0001`. All or none; nothing can be added after its transaction.
- `batch_lot`: the weights of the packet's LAST weighing, copied by the trigger. What must come back is what the shop weighed, not what the bill says.
- `batch_result`, once per batch, never changed: MELTED (bar weight and touch), SOLD (amount before tax), BACK (as it was). The database works out expected fine, fine in the bar and the loss.
- `lot_use`: one packet or bar taken out for something else (new jewellery, sold over the counter), with a reason.
- New places: SENT, MELTED, SOLD, USED.

| Case | What happens |
|---|---|
| A bar comes back | It becomes a packet, `MAIN/OG/0001-BAR`, at the COUNTER: somebody other than the one who recorded it weighs it blind. Its value is what the shop gave for its packets |
| Came back as it was | At the counter again, weighed again |
| Void of a bill whose gold is out, melted, sold or used | Refused (CFG09). Agreed with the user: gold that is gone can't be given back. After BACK it can be voided again |
| A packet younger than 7 days | A warning before sending, for that reason; never a refusal |
| Batch and void, or two batches, at the same moment | The packet's row lock, always in id order: one wins, the other is refused |
| Lost answer | Same key, same answer, as with weighings. Taking out: the same reason again is no error |

**No limit for the loss.** What is normal differs per refiner and we have no jeweller's figure yet, so every melting is in the evening summary with its loss, and the list shows the loss per receiver as a percentage of the sums (never an average of percentages).

Summary, content version 4: sent out (the day's part); melted, sold and taken out (needs attention); batches out for 7 days or more, every evening until there is a result. Never the receiver's name or the typed note.

Known limits: no money is booked here. A sale needs its own tax invoice and a refiner's charge its own payment; the fields only note them. Which paper goes along (delivery challan, ITC-04) is a question for the CA. A wrong result can't be corrected yet. A bar used for new jewellery isn't linked to the new tag.

## D23 in detail: the owner's evening summary (migration 123)

One branch, one day, a few lines: on a page (`/summary`) and as the text of one message. Code: `Summary/`, schema `summary`, screens `features/summary`. No AI in it.

### What it says
- Sales (bills, amount, weight per metal), received per payment mode, voids (bill, date, amount, by whom), paid back for voids, old metal taken in, discounts above the shop's limit (rupees per bill, ₹2,000 unless changed), estimates made and never billed, the closing (difference, how often counted) or "not closed", and stock counts ended that day: missing pieces, or cancelled.
- **Order**: what needs attention, then what came late, then the day. A quiet day is three lines.
- **The existing sums**: `DrawerSums` (bills list, day close), `EstimateStatus.NeverBilled` (estimates list), `StockCountSql.Stored` (the count's own page). Only weights, old metal and discounts are new SQL, because no screen had them. A voided bill's money is in "Received", as on the bills list; what was given back has its own line.
- **Numbers and codes are stored, not sentences** (`day_summary.content`, with a version). `SummaryLines` makes the lines, for the page and for the message, so the two can't differ. "Never billed" is what was true when the summary was written.
- **No customer data**: no name, phone or PAN is read. Staff names are.
- **The reason of a void is not stored and not sent.** People type customers' names into it, and this table can never be changed. The page reads it from the bill, each time.
- The message has at most 1,024 characters (WhatsApp's longest template text). At most 4 attention and 3 late lines, then "More on the summary page: N". The attention lines are sorted for it (content version 7): the drawer, missing pieces, goods sent back to suppliers as one line, voids, cash to suppliers as one line, payments taken back, then the rest. No line is cut in the middle.

### When
- `SummaryWorker` looks every 30 seconds: one cheap query per client (index look-ups per branch). Due is: the day is closed, or the shop's time has come (22:30 unless changed; 12:00 to 23:55).
- **Once per branch and day, never changed**: UNIQUE (branch, day), and triggers refuse UPDATE, DELETE and TRUNCATE (`CFD01`). Days have no gaps (`CFD02`).
- **Start day**: written per branch when the worker first sees it (`summary.branch_start`). Nothing older is ever counted, so a branch with years of bills starts with a normal first summary.
- **Late**: `summary.day_item` holds every bill, void, closing, count, estimate, receipt, opening balance (D24), purchase, supplier payment, return, credit note and money back (D27) a summary counted, each in one summary only (primary key). Late = dated an earlier day and not in there. No times are compared, so a bill that was still being saved while its summary was written is found the next day.
- **Fast after years**: the search covers at most 31 days and never goes before the start day. Per kind it uses `idx_sales_invoice_branch_date`, `idx_sales_invoice_voided`, `ux_cash_closing_day`, `idx_stock_count_branch`, `idx_sales_estimate_branch_date`, and then the primary key of `day_item`. A test checks that the plan can use them.

| Case | What happens |
|---|---|
| The API restarts | Nothing is remembered in the program; the next run reads what is due |
| Two API instances | Both may start; the second insert fails on UNIQUE (branch, day) and that instance goes on |
| Server off at that hour, back the same day | Written at the first run |
| Server off for days | The missing days are written in order, 7 per run. Only yesterday and today get a message; the next one says that one is missing |
| The day is closed after the summary was written | The closing is in the next summary, as late |
| An error in one branch or client | Logged; the others go on |

### Nobody is signed in there
The worker gets client and branch explicitly, never from a request. It writes as `SYSTEM:SUMMARY` (client seed 003): role SYSTEM, inactive, no login in the control DB, hidden from the staff list. A trigger refuses to change it or to make it active (`CFD07`).

### Sending
- **Off until the owner switches it on**, per branch. The settings page says that the shop's figures and staff names then go to WhatsApp (Meta).
- **Senders** (`ISummarySender`): `off` (default) and `folder` (one text file per message, without the phone number; refused outside Development and tests). With `off`, sending can't be switched on. There is no WhatsApp connection yet: `docs/whatsapp-options.md`.
- **Outbox** (`summary.message`): WAITING → SENDING → SENT, GIVEN_UP or UNKNOWN. An ended message never changes, nor does any text (`CFD04`). Every try is a row in `message_event`.
- **Never twice**: a try is claimed and committed before anything is sent. If the API stops in the middle, the claim runs out after 5 minutes and the sender is asked what became of the message (`FindAsync`). "Not sent": it is tried again. "Can't tell": UNKNOWN, and never repeated. A missing message is better than two.
- **Failures** wait 1, 5, 15 and 60 minutes, then 3 hours each; given up after 24 hours and shown on the page.
- **Silence means something is wrong**: a quiet day is written and sent too, and the settings page says so. If yesterday's message was given up, is uncertain, still waits or was never made, today's first line says so.
- **Phone**: Indian mobile, typed twice when it changes. It stands only in `summary.setting`, hidden in the change history, read at the moment of sending, never in a message row, an error or a log.

### Rights
Table in D14. This branch only. The database also refuses settings written by anybody but an active OWNER (`CFD05`).

### Where an AI sentence could go later
In `SummaryJob.WriteAsync`, between storing the summary and creating the message: one sentence made from the stored numbers, in its own column, marked as AI on the page and in the message, behind the `ai` module switch. The lines stay as they are, so without AI nothing is lost, and a slow or failing AI must never hold the message back. It would send the shop's figures to one more company: the owner needs a second switch for that.

### Known limits
- **Two instances need clocks that agree** to a few minutes: claims are compared with the API's clock. More than 5 minutes apart, one could ask about a message the other is still sending.
- **The phone is typed twice, not proven.** A real sender must first send a code to it.
- **UNKNOWN is never repeated**, so that evening's message may be missing. The page and the next message say so.
- A void is dated by the database's clock, which the tests can't move: around midnight only bills are tested.
- Texts are English until the languages branch is merged; the message is written in English (`SummaryMessageText.Language`).

## D24 in detail: udhaar, the customer's account (migrations 124, 129)

A known customer pays part of a bill now and the rest later, and the shop always knows who owes what. Rupees only. Code: `Ledger/`, `Sales/Billing/CashLimitCheck.cs`; schema `ledger`; screens `features/udhaar` and the bill.

### Tables (schema `ledger`)
- **`account_entry`**: one row per thing that changed what a customer owes. Above 0 they owe more, below 0 less. Kinds: `OPENING`, `BILL`, `BILL_VOID`, `RECEIPT`, `PAID_BACK`. Party, branch, Indian day, the bill or receipt behind it.
- **The balance is always `SUM(amount)`** and is stored nowhere. Below 0 the shop owes the customer (credit).
- **`receipt`**: money in, or credit paid back (OUT). Own number `PPPP/RYYYY/NNNNNN` per branch and financial year (`receipt_number_series`), one payment mode each, name and phone as printed.
- **`receipt_bill`**: which debts a receipt was given for. It names the ACCOUNT ROW of the bill, never the invoice: a foreign key to the invoice would lock the bill's row, and a void (bill, then customer) and a receipt (customer, then bill) could deadlock.
- All three are append-only for everybody. A mistake is corrected by an opposite row that names the first one, once. Change history (D15) is on all three.
- `sales.invoice.rest_on_udhaar`: the counter asked for it. Without it an underpaid bill is refused as before, so a mistyped amount never becomes a debt.

**"Still due"** per bill is worked out, never stored. `AccountSettler` (pure C#) is the only place: it replays the account in order; what was taken back is left out together with the row that took it back; a new debt first uses the credit there is; named money pays its bill; the rest pays the oldest debt; what is left is credit. So there is never credit and an open debt at the same time.

| SQLSTATE | Code | Refused by the database |
|---|---|---|
| `CFL01` | `ACCOUNT_APPEND_ONLY` (409) | UPDATE, DELETE, TRUNCATE of the three tables |
| `CFL02` | `ACCOUNT_ROLE_NOT_ALLOWED` (403) | a row by a role that may not write it |
| `CFL03` | `ACCOUNT_CORRECTION_INVALID` (422) | a correction that is not the exact opposite, or of a correction |
| `CFL04` | `OPENING_EXISTS` (409) | a second valid opening balance |
| `CFL05` | `ACCOUNT_RECEIPT_MISMATCH` (409) | at COMMIT: a receipt without its account row, or one that names more than its amount |
| `CFL06` | `ACCOUNT_MOVED` (409) | a bill above the limit, or more paid back than the credit |
| `CFV02` / `CFV07` | as in D18 | at COMMIT: a posted bill with a balance and no account row / a void one whose balance is still on the account |

**Fine gold later (not built).** Add a nullable `metal_type` and `fine_wt NUMERIC(12,3) DEFAULT 0` to `account_entry`, and widen the check to "amount or fine_wt is not 0". Stored rows stay as they are. A rate cut is then two rows in one transaction: gold off, rupees on.

### Giving udhaar
- Only a known customer, never a walk-in (`UDHAAR_NEEDS_PARTY`). Balance after the bill ≤ `credit_limit_inr`; nobody can override it, a manager can raise the limit. Limit 0 means no udhaar, but a customer with credit may use it.
- **Lock order** (D18, extended): draft or bill → branch (shared) → **the customer's row** (`FOR NO KEY UPDATE`) → cash: customer, then phone → tags by id → number series. A receipt: branch → customer → cash → its series. A void: bill → customer → tags. Changing the limit takes the same customer row. Two counters therefore can't pass the limit together (tested).
- **A bill paid in full** takes no such lock and reads no account; only a cash bill's daily sum also looks at receipts.
- **Two records with the same phone** have two limits. The bill warns and shows what the other one owes; it doesn't refuse.
- A customer with a balance (either way) can't be deactivated.

### Receipts
- The money goes on the oldest debt first; the counter can change each part. What is named for no bill is on account and pays the oldest.
- More than is owed needs a second confirm and stays as credit. A cashier may do that; paying credit back needs `udhaar.correct`.
- A receipt carries what the screen showed as due. If that changed, nothing is saved (`RECEIPT_DUE_CHANGED`) and the new amounts are shown.
- **Lost answer**: same key, same receipt (`alreadySaved`). Same key with other content: the stored receipt is shown and the screen says so. Another branch's key is refused.
- The date is always today. A bounced cheque is a correction of its receipt.
- Only the branch that wrote a receipt corrects it: the money went into that drawer.
- **A typed address** for which the role has no right (`/udhaar/owing` for a cashier) shows "This page doesn't exist" and asks the server for nothing (`permitted`, a `canMatch` guard on every `/udhaar` route). The API answers 403 all the same.
- **Prints are counted** (`ledger.receipt_print`, migration 129), as a bill's: the server counts the copy BEFORE the dialog opens. The first paper says "Original", later ones "Reprint, copy N", when and by whom, so an old receipt can't pass as the receipt for new money. The database sets number, user and time itself and queues two counters on the customer's row. A lost answer prints nothing; the copy may be counted, so the next one says "Reprint", never the other way round. The browser's own print menu gives one line instead of the receipt. Only who may take money may print (AUDITOR sees how often it was printed). The paper is English (D9).
- The paper (A5): more than 6 bills stand in two columns, and the balance, number and signatures stay together, so a signature is never alone on a second page.

### Cash limit (section 186)
One shared check, `CashLimitCheck`: cash stays below ₹2,00,000 per person and day (bills and receipts, all branches, by customer or phone), and per bill on all days together.
- **Credit that came in cash counts for the bill that uses it.** ₹1,50,000 cash advance on Monday; on Thursday a bill of ₹2,50,000 with ₹60,000 cash, the credit and ₹40,000 on udhaar: refused, 2,10,000 cash for one bill. With ₹49,999.99 cash: allowed.
- **A receipt corrected on a later day**, two rules:
  - *Section 186*: it comes off the day and the bill of the ORIGINAL receipt.
  - *Drawer*: the opposite receipt counts on the day it is MADE. A closed day never changes.
  - Example: Monday ₹1,50,000 is entered as cash for bill A, but it was UPI. On Thursday it is corrected and entered again as UPI. For section 186, Monday and bill A now have ₹0 cash. In the drawer Monday keeps +1,50,000 and Thursday has −1,50,000. So Monday's closing was short by 1,50,000 and Thursday's correction explains it.
- Paying credit back in cash makes no room for more cash.

**Assumptions for the CA:**
1. One transaction is one bill, and an opening balance is one transaction.
2. When a bill is voided, cash received for it counts for the bill it pays next.
3. An opening ADVANCE: the owner enters how much of it was cash (`account_entry.cash_part`, required, 0 included). That part counts for the bill that uses the advance, and it is used first, so a mixed advance never hides cash. Advances entered before migration 129 count as no cash.
4. Taking an advance in cash and paying credit back in cash are allowed (other limits may apply to advances and repayments).
5. One branch may take money for a bill of a branch with another GSTIN.

### Void of a bill with a balance
The refunds equal what was paid at the counter (`paid_total`), as before (migration 116). Later receipts are not paid out: they first pay the customer's other debts, and what is left is credit. The void panel says so before the second F4.

Bill ₹1,00,000, paid ₹40,000, on udhaar ₹60,000, unless the row says otherwise. "+" = the customer owes, "−" = credit.

| Before the void | Refund at the counter | Balance before → after |
|---|---|---|
| No receipts | 40,000 | +60,000 → 0 |
| Receipt 25,000 | 40,000 | +35,000 → −25,000 |
| Receipts 60,000 (all paid) | 40,000 | 0 → −60,000 |
| Receipt 25,000, and 30,000 owed on bill B | 40,000 | +65,000 → +5,000, on B |
| Nothing paid at the counter | none | +1,00,000 → 0 |
| Bill 50,000: 20,000 cash and 30,000 old credit | 20,000 | 0 → −30,000 |
| Receipt 25,000, then that credit is paid back after the void | 40,000 | −25,000 → 0 |
| Receipt 25,000, corrected after the void | 40,000 | −25,000 → 0 |
| Receipt and void at the same moment | 40,000 | receipt first: it becomes credit; void first: a receipt naming the bill is refused |

### Opening balances
One valid row per customer, by OWNER or ADMIN: what they owe or their advance (and how much of it was cash), since when, a note. A wrong one is taken back by its opposite, with a reason, and entered again. It may be above the limit, because the debt exists.

### Every place that counts money
| Place | What changed |
|---|---|
| Bills list, strip | Received on accounts and given back per mode; both are in "In the drawer"; "On udhaar" of the days' bills |
| Bills list, rows | "Still due", one query for the whole page |
| Day close, day page and its print | Cash receipts in and out are lines of the expected amount; card, UPI, bank and cheque totals include receipts; receipts after a count are named; late ones are late cash |
| Evening summary | New udhaar, receipts per mode, opening balances; credit paid back and every correction under "attention". `day_item` kinds `RECEIPT` and `OPENING`, content version 2 |
| Section 186, one day | Receipts count with bills |
| Bill print | Paid and balance due as posted; a later copy also says what came in since and what is due that day |
| Void panel | What becomes of the customer's account |
| Not affected | Estimates, stock counts, rates, GST (the tax is due on the bill, paid or not), the golden bills (same paisa) |

**Hidden cash (D21).** While cash is hidden from a cashier, the CASH receipts are left out too, and no total over the modes is sent or shown: total minus UPI and card would be the cash. "On udhaar" stays: net payable is hidden, so it gives nothing away. The closing screen names only how MANY cash receipts came later.

### Rights
Table in D14. **An account is one customer's across all branches** (a deliberate exception to D2, else the limit would hold per branch only): every branch sees day, number, branch name and amount of all its rows. Another branch's bill or receipt can't be opened, and a customer that belongs to one branch is seen only there. The list of ALL who owe, or have credit (a filter of the same page, oldest first), with phones, is its own permission without CASHIER; a cashier sees the one customer they looked up.

### What a dishonest cashier could still do
| Trick | What makes it visible |
|---|---|
| **Take cash and write no receipt** | Nothing in the software: the drawer balances, because CaratFlow never heard of the money. The debt stays, so it shows when the customer hears their balance: on the next bill, receipt or printed account, or when the owner calls the oldest debts in "Who owes". What helps: a sign at the counter, **"No printed receipt, not paid"**, somebody other than the cashier calling about old debts, and printed accounts for customers |
| **Hand out an old receipt, printed again, for new money** | The paper says "Reprint, copy N" with today's time and the name; the receipt's page shows how often it was printed |
| Write a smaller amount than was taken | The printed receipt shows amount and balance. The same calls |
| Cover it with the next customer's money (lapping) | Debts that stay old although the customer "has paid"; the receipt's name and number |
| Give udhaar to friends | Only up to the limit, which a cashier can't change; new udhaar in the evening summary |
| Enter cash as UPI and keep the cash | The UPI total against the bank or the app's report (D21) |
| Void a bill to turn receipts into credit | The void is in the summary; paying credit back needs a manager and is under "attention" |
| A manager corrects a real receipt and keeps the money | Under "attention" in the summary with both numbers and the name; the customer holds the paper |
| An ADMIN takes an opening balance back | Under "attention", with the name; change history |

### Speed
Measured through the endpoints as `caratflow_app` (Release build, PostgreSQL 18 in a container on the development PC): 10,000 customers, 2,000 of them owing, 30,000 bills, 20,000 account rows. 20 to 30 calls each.

| What | Median | 95% under |
|---|---|---|
| Who owes, first page | 183 ms | 219 ms |
| Who owes, page 30 | 166 ms | 191 ms |
| Who owes, by name and older than 90 days | 129 ms | 181 ms |
| Bills list with "still due", today | 12 ms | 16 ms |
| Bills list, a whole year, 50 rows / 500 rows | 46 / 55 ms | 57 / 68 ms |
| One account / the balance on the bill | 4 / 4 ms | 6 / 5 ms |
| Post a bill with a rest on udhaar | 37 ms | 40 ms |

- No query per row: who owes takes three queries for everybody, "still due" one per page. Who owes grows with the number of customers who OWE (the oldest open debt needs their whole account), not with all customers.
- **Paid in full, before and after D24** (commit 8ba6539 against this branch, 30,000 bills, about 100 posts per mode and run, three runs each in turns): UPI median 28 to 33 ms before, 26 to 41 ms after; cash 31 to 36 ms before, 29 to 42 ms after. The runs of one version differ more than the versions do, and the last run of each was 28.5 before and 26.4 after for UPI. No slowdown was found, but these runs can't rule out one of a few milliseconds.

### Release note
- Migration 124 stops if a posted bill with a balance exists. None can: every earlier version refuses one.
- **A previous API version on the new schema**: its void of a bill with a balance is refused (`CFV07`), never half done. Its day count knows no receipts and stores 0 for them, so the next closing shows that cash as late. Close the day with the new version.

### Known limits
- No message to a customer about their debt, and no interest.
- Texts are English until the languages branch is merged.

## D25 in detail: stock import from a CSV file (migration 125)

A new shop brings in its stock in one evening. Code: `Inventory/Import`, table `inventory.stock_import`, screens `features/stock/import`, guide for shops: [ops/stock-import.md](ops/stock-import.md). OWNER and ADMIN, into the signed-in branch only.

### The file
- CSV only, read by our own parser (`CsvText`): UTF-8 with or without BOM, comma or semicolon (the header decides), quotes. At most 5 MB and 10,000 pieces. The file itself is never stored on the server.
- **Columns** (`StockImportFile.Columns` is the only list; the page and the template read it): `tag_no`, `category`*, `purity`*, `gross_wt`*, `stone_wt`, `net_wt`, `fine_wt`, `making_type`, `making_value`, `huid`, `supplier`, `cost`, `received_on`, `remarks`, and three groups `stone1_…` to `stone3_…` (`type`, `pieces`, `weight`, `unit`, `rate`, `amount`). * = must be filled.
- **Stones in a flat file**: up to three lines per piece. A piece with more is left out of the file and entered on the tag page: every stone counts in the net weight.
- `stone_wt`, `net_wt` and `fine_wt` are only compared with our calculation. A difference is a problem, never corrected silently.
- Both making cells empty: the category's making charge, as the tag screen fills it in (with a warning). `cost` needs `stock.viewCost`; without it the column is refused.
- **Refused, never guessed**: a comma in a number (1,234), a date with the month first or two digits for the year, a date in the future, what Excel made of a HUID or number (`1.00E+05`, `01-Feb`), a cell with only `?` (letters lost in the other CSV format), an unknown or doubled column, more cells than columns, .xlsx, other encodings.
- 03/04/2025 can't be told from 04/03/2025. Days come first, and the check shows the oldest and newest date.
- An unknown category, purity, stone type or supplier is a problem that names it. Masters are never created. A category may also be given by its name, if only one active category has it.

### One set of rules
`StockImportRules` turns a row into the input the tag screen sends and calls the same methods: `TagService.CheckInputs`, `CheckMasters`, `BuildStone`, `CheckWeights` (with `TagWeights`). It adds only what needs the whole file: the same number or HUID in two rows. A new tag rule without a column for its field throws, so it can't be forgotten. A test compares an imported piece with a typed one, column by column.

### Exactly what was checked
1. The browser reads the file once and sends the same bytes twice. Changing the file on the disk changes nothing.
2. CHECK runs in a transaction that PostgreSQL has set to READ ONLY. Without a problem it returns a **fingerprint**: a hash of every row as understood, with ids, touch, prefix, making and date.
3. IMPORT does the whole check again inside its transaction, with the masters locked. Any problem or another fingerprint: `409 STOCK_IMPORT_CHECK_AGAIN`, nothing stored. So a purity changed in between, or midnight for rows without a date, needs a new check.

The number that a row without `tag_no` will get is not part of the fingerprint.

### Tag numbers
- An old number is kept, in capitals (`rg42` and `RG42` are one piece, also for the scanner). 1 to 20 characters: A–Z, 0–9, `-`, `/`, `.`.
- **It never collides with ours**: our numbers are 1 to 6 letters and at least 5 digits. An old number of that shape moves that prefix's counter to at least itself, also when no category uses the prefix yet. Our counter can never produce any other shape.
- The import moves the counters **before** it reads which numbers exist, so a tag being saved at that moment is seen. The check rejects a number any tag ever had, also a sold or removed one, in any branch.
- **Jump warning**: an old number that alone moves the counter by more than 1,000 is shown with row and number (at most 20). It doesn't stop the import: the shop may really be there. A counter never goes back.
- **Lost zeros**: a spreadsheet that opens the CSV again turns `00042` into `42`, a valid number that the label's scan never finds. When some old numbers are only digits and none of those starts with 0, a warning gives how many and the shortest one. One with a zero in front proves that they survived. Only a warning: a shop may really number without zeros.
- **LibreOffice can turn the HUID `100E03` into `100000`**, a valid HUID, and nothing can show that. So the page and the guide say: the master is an .xlsx with `tag_no` and `huid` as Text, mistakes are corrected there, and the CSV itself is never opened.
- An own-shape number with more than 12 digits is refused, and so is `TEST`: it is the code on the label printer's test label.

### Cases
| Case | What happens |
|---|---|
| One bad row in 5,000 | Nothing is stored, no number is used |
| The same file again, renamed, sorted or saved by another program | `STOCK_IMPORT_ALREADY` with number, time and person: UNIQUE `content_hash` over the rows. Per client, not per branch; another branch gets no details |
| One row changed, then imported again | Another file. The kept numbers and HUIDs are "already used". Rows without both only give the warning "looks like a piece already in stock" |
| Lost answer, double click | The same `import_key` answers what was stored |
| Two people at once | One after the other (advisory lock). The second sees what the first stored |
| A counter saves a tag meanwhile | Same number or HUID: `CHECK_AGAIN`. Otherwise both are stored |
| A stock count is open in the branch | Refused, and the count is named (`STOCK_IMPORT_COUNT_OPEN`) |
| A count starts while the import runs | Not refused, and right by D20: the pieces have ENTRY movements after its start list, so unscanned ones are "to check", never "missing". Tested |

### Which tags came from it
Each piece has one ENTRY movement with `ref_doc_type = 'stock.import'` and the import's id; no second table. `stock_import` holds branch, file name, content hash, pieces, who and when. UPDATE, DELETE and TRUNCATE are refused (`CFS11`), and at COMMIT the movements must be exactly its pieces (`CFS12`). "Past imports" shows the weights of the import and the status of today; a piece in another branch can't be opened (D2).

### A wrong file
No undo button: pieces may be sold or estimated already. A few wrong pieces are corrected one by one. Mostly wrong and nothing else entered since: restore the backup. Otherwise the pieces are removed one by one, and because a removed number is never used again, they need new labels (accepted for now). So a shop imports into a **separate practice client** first; the page says so in one line.

### The downloaded problem list
Made in the browser. Every cell is quoted, and text starting with `=`, `+`, `-`, `@`, a tab or a line break gets a `'` in front, so Excel never runs it.

### Measured
On the developer's PC (test container, API and database on one machine), 5,000 pieces, most with old numbers (half of them of our own shape), a third with a stone line, each with a HUID, while three others worked without a pause: check **0.5 s**, import **4.2 s**. Longest wait of another counter: saving a tag of the **same prefix 4.0 s** (it waits for the number series until the import has committed), a tag of another prefix 0.18 s, pricing a bill 0.20 s. 10,000 pieces (the limit): check 0.5 s, import 8.9 s, same prefix 8.7 s. A shop's server is slower; the test fails above 50 s, because NGINX gives up after 60 s.

### Still open
- **Evening summary (D23)**: AGENTS.md asks for a line for every new kind of document that moves stock. An import has **none yet**: the udhaar branch changes the CHECK of `summary.day_item`, and two migrations would overwrite each other. Until then the owner sees an import only under "Past imports" and in the change history.
- Texts are English until the languages branch is merged.
- The guide's restore replaces the whole database. There is no way to take back one import alone.
- A tag number that ends like a file (`X.js`, `X.css`) is not found by the scan box behind NGINX, which takes the address for a file. Judged too rare to forbid.

## D26 in detail: tag labels (migration 126)

A stock count (D20) and the billing counter scan a tag number. This is the label they scan.

### What it says
- **Part 1**: the code, the tag number as text, the purity code, the HUID (the first one, "+2" when there are two more).
- **Part 2**: short shop name, gross (G), net (N) and stone weight (S; no line without stones). On the smallest label the shop name is left out when there is a stone weight: small text that nobody can read helps nobody.
- **Never a cost, supplier, making charge or price.** The answer of the server (`TagLabelDto`) has no such field, and a test holds the whole list of its fields.
- The code holds the tag number and nothing else, so a scan is the same as typing the number.

### The code
- **QR, version 1** (21 × 21 modules), always. A bar code of a tag number (Code 128) needs about 25 mm at 203 dpi and does not fit beside text on these labels. QR needs a **2D scanner**; a laser scanner that reads only bars can't read it.
- Error correction is the highest that fits: H up to 10 characters, Q up to 16, M up to 20 (the longest tag number).
- Our own encoder (`label/qr-code.ts`, explained step by step in comments). Tested against the worked example of the standard, module by module against another encoder's output, and decoded with `jsqr` (a dev dependency, exact version, never in the app).
- **Every module is a whole number of printer dots** (at least 0.25 mm: 2 dots at 203 dpi, 3 at 300). Otherwise the driver rounds some modules up and some down, and a small code gets unreadable. That is why the printer's dpi must be set.

### Sizes
| Preset | Printable parts | |
|---|---|---|
| 100 × 15 mm | 2 × 30 mm | |
| 81 × 12 mm | 2 × 27.5 mm | default |
| 66 × 10 mm | 2 × 20 mm | |
| Own size | both parts free, not overlapping | 20 to 120 × 8 to 80 mm |

**These are ASSUMED**, from sellers' lists, not measured: above all the 2 × 30 mm of the first, and that both parts lie at the left end with the tail on the right. Check them on a real roll. The tag may fold over its long edge: "Turn part 2 upside down" is for that.

- **The shop's settings** (`inventory.tag_label_setting`, per branch): size, parts, gap, turned, short shop name.
- **This PC's settings** (browser storage): dpi and a shift of up to 5 mm. Another counter may have another printer.
- **The test label** has outlines, a millimetre ruler and the code `TEST`. It uses what is on the screen, saved or not, and is not counted.

### Printing
- Through the browser (`printNode`, as bills), `@page` = the label without the gap, one label per page.
- **Tag page**: Ctrl+P prints the piece the button names: the one on the screen, or after "Save and next" the one saved last, also while the next is being typed. Never by itself. A piece that has a label asks first; the next Ctrl+P prints.
- **Stock list**: Ctrl+P shows how many labels the filter gives, a second Ctrl+P prints. Only pieces without a label; reprints are a choice of their own (Alt+I). Enter does nothing there, because a scanner sends Enter. The grid's row selection is not used: the filter decides.
- **Labels always come in tag number order**, whatever the list is sorted by, so a range of numbers is always a piece of the roll.
- **Paper jam, or a lost answer**: 500 labels are counted when the print opens, also if the roll stops at the 40th. So a bulk print shows its first and last tag number and how to go on, and keeps showing it while the filter is set: filter Tag no. "Between" the first missing number and the last one, Ctrl+P, Alt+I for reprints, Ctrl+P. For this the grid's text filters have "Between". Pieces in that range that had a label before the bulk print get one more as well: destroy those, a spare label can stand in for a piece (D20). The pieces printed again show up in the next count's "label printed again" group, which is right: they had two.
- At most 500 at once, because Chrome's preview gets slow. Without reprints the next Ctrl+P takes the next 500.
- Only pieces IN_STOCK in this branch. **All or nothing**: one piece that can't be printed stops all, and is named.
- The browser sends how many labels it showed for each piece. If the server knows another number, someone printed meanwhile, and nothing is printed (`LABEL_PRINTED_MEANWHILE`).
- **A lost answer** prints nothing and says so. The server may have counted a label; the next try finds that out and asks.
- Tags are locked in ascending id order, as billing does, so many labels and a sale can wait for each other but never deadlock.

### What must be set on the PC
1. Printer driver: paper = the label's width and height, label with gaps, the gap, margins 0, no scaling. Direct thermal or ribbon as the roll needs. Then calibrate, so that the printer finds the gap.
2. Chrome's print window: this printer, this paper size, margins None, scale 100, headers and footers off. Chrome remembers it.
3. Test label: 10 mm must measure 10 mm. If only the place is wrong, use the shift.

**When ZPL or TSPL (the printer's own languages) would be needed**: printing without a print window; knowing whether paper came out; a driver that can't be stopped from scaling; many hundreds of labels at a time. It needs a small program on each PC (a browser can't reach the printer) and one version per printer language.

### Every print is stored
- `inventory.tag_label_print`: tag, copy number, who, when, the tag's row version, and what stood on the label. Append-only: no right for the app, and a trigger for every login (`CFS10`). It counts **opened** prints, as with bills (D18): the browser can't tell whether paper came out.
- **Label out of date**: another row version and another purity, weight or HUID than on the last label. The version alone would be wrong, as it also moves with the cost or the remarks. Something new on the label must be added to `TagLabelService.Content` and to the table, or its change goes unnoticed. The shop name is not looked at.
- **In a stock count**: closing copies the number of labels, the last time and name into the result, so later prints never change a closed count. Older counts have none. The group "Found, label printed again" shows the newest first, in neutral words: labels tear, and corrected weights need new ones.
- Rights: table in D14. Without `stock.countView` the server leaves the history out of the tag.

### Known limits
- **Not tested on a real label printer or with a real scanner**, only as PDFs from Chrome at 203 and 300 dpi, read by an independent program (ZXing).
- A label written with another program, or a photocopy, is not seen by CaratFlow.
- A PDF page is rounded to 1/72 inch, so up to 0.2 mm off the label's size; the drawing itself is not scaled.
- Cutting off the old label is up to the shop: CaratFlow can't know whether it still exists.

## D9 in detail: languages (English, Hindi, Gujarati)

### What is translated
- Every text of scope CLIENT, SERVER and BOTH: captions, hints, column names, options, validation and server messages, titles. Hindi and Gujarati come from one CSV per language, `Api/CaratFlow.Api/Database/Control/Translations/{hi,gu}.csv` (`code, english_title, english, title, text`). `node Api/CaratFlow.Api/Database/Control/Translations/make-seeds.mjs` checks them and writes the control seeds `900_SeedTranslationsHi.sql` / `901_SeedTranslationsGu.sql`. Those seeds run on every migration (RunAlways) and **update** a text that differs (`ON CONFLICT ... DO UPDATE ... WHERE IS DISTINCT FROM`), so a corrected CSV reaches existing databases. A code dropped from a CSV is not deleted from the DB: it then still shows its old translation, so correct it rather than removing it.
- Trade words follow `docs/glossary-languages.csv` (words marked UNSURE need a shop's check). English words a counter uses as they are (bill, tag, cash, GST, HUID, making in Hindi) stay English in the script of the language.
- Kept identical in all three: `{{placeholders}}`, key names (F9, Alt+Q, Enter, Esc), digits 0-9 (never Devanagari or Gujarati digits), the rupee sign, and how amounts and dates are written (`en-IN` grouping, dd/MM/yyyy). `TranslationTests` checks every code: both languages present and non-empty, same placeholders, same key names, same numbers and rupee signs, CSV = DB = current English (a changed English text makes the test fail until its translations are revised).
- `Translations/not-translated.csv` names texts that still wait for Hindi and Gujarati; they show in English. It is empty since 2026-12-26 and may only get shorter: a new text comes with its translation. All translations (about 1,670) still need a check by a person who speaks the language (`docs/translations-review.csv`).
- Unknown language → English. A missing translation shows the English text, never the code (server: `MessageService` falls back to `en`; browser: the English dictionary is loaded next to the chosen one).

### What stays English
- Everything printed or meant for paper: bills (`PRINT_*` codes have no Hindi or Gujarati row; the print page reads them with `msgEn` and is marked `lang="en"`), estimates, the stock count result's print, the day-close page (it is the paper, so it is English on screen too), amount in words, the SAMPLE band. A later printed report follows the same rule.
- Logs, the CLI, docs, code, stored codes (`IN_STOCK`, `CASH`, `POSTED`) and anything a user typed (names, addresses, remarks): never translated.

### The choice
- On the sign-in page (buttons) and in the top bar (a list), each language named in its own script (English, हिन्दी, ગુજરાતી). Remembered per browser (`localStorage cf_lang`); a switch changes the texts in place, without a reload, so a half-made bill stays. The page's `<html lang>` follows, so the browser picks the font (Nirmala UI on Windows); lines are 2 px taller in Hindi and Gujarati only.
- API requests carry `Accept-Language` with the chosen language (set by `api.interceptor.ts`), so server messages come back in it.
- Today the browser fetches its language's texts from `GET api/common/messages?lang=` at start and on a switch, and caches them per browser; the static JSON per language built at build time (the decision above) is not built yet.

### Keyboards
- Shortcuts are matched on the physical key (`KeyboardEvent.code`), so Alt+letter and F-keys work with a Hindi or Gujarati layout.
- The bill's scan box and the stock count's scan box turn a key typed with such a layout back into the Latin letter or digit of the same key (`latinForKey`), so a scanner or a cashier on a Hindi or Gujarati keyboard still types `RG00012`. Not covered: an input method (IME) that composes characters; its text goes in as composed (wrong script), and the tag is then not found.

## D27 in detail: purchases, step 1 (migration 132)

Until now a supplier's bill was stored nowhere: a tag had a supplier and a typed cost, and if 10 rings came and 9 were tagged, nobody noticed. Server: `Api/CaratFlow.Api/Purchases` (`api/purchases`), tags through the tag screen's own save (`purchaseLineId`). Screens: `Ui/src/app/features/purchases`, menu group Purchases. Plan agreed with the user on 2026-12-26: https://claude.ai/artifact/8G5MkBmayXgu75M5ZM4uYX

### Tables (schema `purchase`)
- `bill`: the paper's figures, supplier's name and GSTIN as they were, our number `MAIN/P2627/000001`. GST as on the paper, with its kind (NONE, INTRA, INTER) from the GSTIN's state and the branch's.
- `bill_line`: pieces of one category and purity. Weights, what the supplier charges in % (wastage included) and its fine weight, rate, stones and making, amount. The charged fine weight is stored from day one for the fine gold balance of step 4.
- `bill_cancel`, `line_close`: new rows with a reason, never an edit.
- `account_entry`: + the shop owes more. The balance is always the sum. Written only by triggers, so no code path can forget it.
- `inventory.tag.purchase_line_id`: NULL for every tag without a bill. It never changes.

All append-only for everybody. Class `CFB` errors, listed in the migration.

### Rules
| Case | What happens |
|---|---|
| Lines, other charges, GST and round-off (at most ₹10) don't make the paper's total | Refused at the total, with the difference |
| A line has a rate | Its amount must be round(charged fine × rate) + stones and making. If the paper differs, the rate stays empty and the amount is typed |
| GST differs from the shop's rule by more than ₹1 | A warning. The paper's figure is stored: that is what the supplier reports |
| GST, and the supplier has no GSTIN | Refused |
| The supplier's bill number again in the same financial year, with other separators or capitals (`A-12/26`, `a 12 26`) | Refused, naming our number. A cancelled one does not count. `1/11` and `11/1` are two papers (migration 133) |
| A piece too many | Refused under the line's row lock, also for two people at once |
| Weight above what is left | Refused, but 0.010 g per piece of the line is allowed: a tray is weighed once, its pieces one by one. (The plan said "refused"; a strict rule would stop honest tagging at the last ring) |
| All pieces tagged, together lighter than the bill by more than that | A note on the bill's page. No refusal: the pieces are what they are |
| Category, purity, supplier or cost of a piece from a bill | The bill's. Locked on the screen, refused or replaced by the database |
| Its weight is corrected | Counted and costed again |
| Cancel | Only while nothing was ever tagged from it. The account gets the opposite row |
| Tagged by mistake from the wrong line | Not repairable yet: a removed tag still counts as tagged |

### Cost
The share of the line by net weight, up to and including this piece, minus what was given out before; the last piece takes the rest. So the costs of a complete line are its amount to the paisa, whatever was rounded. GST and other charges (hallmarking, freight) are not in it. In a mixed tray a ring with costly stones gets too little: such pieces need a line of their own.

### Rights
`purchase.edit` (OWNER, ADMIN, MANAGER) and `purchase.view` (also AUDITOR). Never a CASHIER: the bill shows costs. The triggers check the roles too. An account shows the bills of all branches, as a customer's does (D24); another branch's bill can't be opened.

### Evening summary (D23, content version 5)
Bills entered (the day's part); a cancelled bill and a closed line (needs attention); bills of 7 days ago or more with pieces still untagged, every evening; pieces tagged without a bill since the last summary, only for a branch that enters purchases. "Since the last summary" goes by the newest tag's id, stored in the summary: ids need no clock.

### Known limits and open questions
- Payments came with step 2, below.
- Loose stones and bullion by weight have no stock of their own, so they can't be received.
- Jeweller: rupees or fine gold? Is wastage extra touch, grams, or inside making? Goods on approval? CA: may the cost leave GST out? The questions about money are at the end of step 2.

## D27 in detail: purchases, step 2: what suppliers are paid (migration 134)

The shop records what it pays a supplier, sees what is due and when, and the day close still matches the drawer. Rupees only. Server: `Purchases/SupplierPaymentService`, `SupplierAccounts`, `SupplierDues`. Screens: Pay a supplier, What is due to suppliers, Payments to suppliers, and the supplier's account.

### Tables (schema `purchase`, all append-only)
- `payment`: number `MAIN/V2627/000001` (V = voucher) per branch and financial year, the supplier and the shop as they were, one mode, amount, reference (all but cash), the date on a cheque, note, save key. The day is always today in India, from the API's clock.
- `payment_bill`: which debts it was given for, by ACCOUNT ROW and not by bill, for the reason in the header of 124. What is not named is on account.
- `payment_print`: every print of a voucher; from the second on the paper says "Reprint, copy N".
- `opening`: what was owed before CaratFlow, or an advance given. Once per supplier, with the day it stood at. The screen warns not to include bills that are also entered as purchase bills.
- `account_entry` gets the kinds `PAYMENT` and `OPENING`.

Triggers (SECURITY DEFINER) write the numbers, the names, the cash total of the day, the copy number and the account row, and check the roles.

**No "paid" flag.** What is still due comes from `AccountSettler`, the class of the customers' accounts (D24). It fitted with one addition: a row may have a day it is due on, and debts are then paid in that order, those without a day last. Customers' rows have none, so nothing changed for them.

**Item from the review of step 1:** the app login could change `cost_amount` alone on a piece from a bill. On such a piece the database now keeps the stored cost in every update that leaves the net weight as it is, whatever else changes.

### Cases: which bills
A = ₹1,00,000 due 10 January, B = ₹60,000 due 20 January, C = ₹40,000 without a day. A minus is an advance.

| Case | Result | Balance |
|---|---|---|
| 30,000 for A | A has 70,000 left | 2,00,000 → 1,70,000 |
| 2,00,000 for A, B and C | All paid, one voucher | 2,00,000 → 0 |
| 50,000 on account | A has 50,000 left | 2,00,000 → 1,50,000 |
| Only C open, 50,000 paid | Asked once more: "10,000 more than is owed" | 40,000 → −10,000 |
| Then a new bill D of 25,000 | D has 15,000 left | −10,000 → 15,000 |
| Then those 50,000 are taken back | C and D are fully open | 15,000 → 65,000 |
| 1,60,000 for A and B, taken back | Both are open again | 40,000 → 2,00,000 |
| Bill E of 80,000 paid, then cancelled (nothing tagged) | An advance | 0 → −80,000 |
| The same, with F of 50,000 open | Pays F; 30,000 is an advance | 50,000 → −30,000 |
| E cancelled, then its payment taken back | Nothing left | −80,000 → 0 |
| An opening balance of 75,000 paid, then taken back | An advance | 0 → −75,000 |
| Two people pay the same 60,000 | The second is refused and sees the new amounts | 60,000 → 0 |
| **Post-dated cheque**: 60,000 for B, given today, dated 15 January | B is paid today. The account and the payments list show the cheque's date; the summary names it from 8 January on | 60,000 → 0 |
| **That cheque bounces** | Taken back with a reason: the opposite payment has its own number and repeats the cheque's date. B is open again, due 20 January as before | 0 → 60,000 |

**Limits for the date on a cheque:** from 3 months back (a bank takes no older one) to 1 year ahead (later is a slip of the finger). A correction repeats the first date, however old.

### What is due
Overdue, the next 7 days (today to today + 7), later, no day; per bill or per supplier. Each account is settled over ALL branches first and cut to this branch's bills afterwards, or a payment made at another branch would leave a paid bill looking open. Suppliers holding an advance are a filter.

**An inactive supplier.** Step 1 let one with a balance be deactivated: they stay in the list, marked. Paying, correcting, cancelling a bill and opening balances are refused until they are active again. From now on a supplier with a balance either way can't be deactivated or lose the supplier flag. The refusal names no amount, because a cashier may edit parties.

**A supplier who is also a customer** has two balances, shown side by side and never set off. The customer's account shows the supplier's side only with `purchase.view`.

### Locks
| Action | Order |
|---|---|
| Payment, correction | branch (shared) → **supplier** → V series |
| New bill | supplier → P series |
| Cancel | the bill's lines → supplier; since step 3: supplier → lines |
| Opening balance, deactivating, print | supplier |
| Count, closing | branch only |
| Tagging | tag series → line |

Nobody who holds a supplier waits for a branch, so nobody waits in a circle. (Step 3 lets a return wait for a line; its order for everybody is below.) Active flag, dues and the day's cash are read again under the supplier's lock. The branch lock makes a count see a payment whole or not at all.

### Day close (D21)
Opening ₹20,000, cash bills ₹50,000, a supplier paid ₹30,000 in cash:

| Case | Expected | Counted | Difference |
|---|---|---|---|
| Paid before the count | 40,000 | 40,000 | 0 |
| Paid after the count | 70,000 | 70,000 | 0; before closing: "1 cash payment to a supplier since this count" |
| Counted again | 40,000 | 40,000 | 0 |
| Closed anyway | next day 70,000 opening − 30,000 late | 40,000 | 0 |
| Taken back the next day, the supplier returned the cash | 40,000 + 30,000 | 70,000 | 0 |
| Taken back the next day, the cash had never left | 40,000, then 1,00,000 | 70,000 on both days | +30,000, then −30,000 |
| 25,000 by UPI | unchanged | | `upi_total` unchanged |

- Only CASH counts. UPI, bank and cheque payments leave the shop's bank account and are on no slip of the counter's machines.
- **A cashier** reads before the count how MANY cash payments to suppliers there were since the last closing and how many were taken back: no amount, no name, no voucher number. After it: one line with the sum, and what was paid after the first count with amount, time and who.
- **The bills list's strip** does not change: it is the money of customers and leaves out expenses too. Both go through `DrawerSums`, and a test holds them together: expected = opening + late + the strip's cash + other cash in − out − suppliers.
- Earlier such cash was typed as an expense. Those entries stay; the entries screen now says that suppliers are paid under Purchases.
- **The previous version** knows no payments. With 12,000 paid in cash its closing is 12,000 short, and this version's next closing is 12,000 over (late cash). So close the day with the new version.

### More than ₹10,000 in cash
To one supplier, on one Indian day, all branches, without what was taken back that day: a warning that must be confirmed, never a refusal. The trigger works the total out under the supplier's lock; if it grew since the screen showed it, the screen asks again. One constant, `SupplierCashRule.DayLimit`. **For the CA:** does section 36(4) of the Income-tax Act 2025 (once 40A(3)) apply with this limit, and to purchases of gold? Two party records of one supplier are not added together.

### Rights
| | OWNER | ADMIN | MANAGER | CASHIER | AUDITOR |
|---|:-:|:-:|:-:|:-:|:-:|
| Pay, take a payment back, print a voucher (`purchase.pay`) | ✓ | ✓ | ✓ | | |
| Enter or take back an opening balance (`purchase.opening`) | ✓ | ✓ | | | |
| See dues, payments, accounts (`purchase.view`) | ✓ | ✓ | ✓ | | ✓ |

Every branch pays the same account, but opens and takes back only its own payments.

### What a dishonest manager could still do
| Trick | What makes it visible, and to whom |
|---|---|
| Record cash the supplier never got | The owner, the same evening: every cash payment is a line with number, amount and name. The voucher has no signature. The supplier still asks for the money |
| **Pay by bank, record cash, take the cash** | The supplier is content and the drawer is right. Only the bank statement beside "Payments to suppliers" shows it, to the owner or the accountant |
| Have the supplier sign for cash that was a bank transfer | The line above the signature names amount AND mode: "Received Rs 12,000.00 in CASH". Whoever was paid by bank would sign something untrue |
| Take a real cash payment back in the evening and keep the money | The drawer is short by it; the summary names both numbers and who |
| Invent a bill and pay it | Its untagged pieces are in the summary after 7 days; closing them needs a reason and is under "attention" |

**The limit of the signature:** a missing or false one helps only if somebody looks at the papers. CaratFlow can't.

### Evening summary (content version 6)
Payments, corrections and opening balances are each counted once. "Needs attention": every cash payment and every correction as its own line. The day: paid per mode, what is overdue and due within 7 days for this branch's bills, and cheques dated within 7 days (number and sum), so that the bank account can hold enough. Never a supplier's name, a reference or a typed reason.

The message has room for four such lines. Since this step (step 3 changed the order again) it puts the drawer first, then voids, a count's missing pieces, cash to suppliers as ONE line (how many, how much, how many above the limit) and payments taken back.

### Speed
500 suppliers, 10,000 bills, 15,000 payments, through the endpoints as `caratflow_app` (Release build, PostgreSQL 18 in a container on the development PC), 20 calls each.

| What | Median | Longest |
|---|---|---|
| Due, per bill / per supplier | 211 / 177 ms | 320 / 478 ms |
| Advances / one supplier's name | 23 / 17 ms | 31 / 22 ms |
| Payments of 30 days / of a year | 11 / 78 ms | 31 / 374 ms |
| One account | 6 ms | 8 ms |

### Known limits and open questions
- Returns, and an advance paid back in money, came with step 3, below. Fine gold and bhav cutting are step 4.
- A bounced cheque is known only when somebody takes it back; nothing reads the bank's messages.
- The release before this one can't START on 134 (D17).
- CA: the cash limit above; TDS on purchases; setting off against a sale; a legal deadline for small suppliers.

## D27 in detail: purchases, step 3: goods sent back to a supplier (migration 135)

Pieces go back to the supplier: they leave the stock, the supplier's account goes down by what was agreed, and the owner sees whether their credit note ever came. Rupees only. Server: `Purchases/SupplierReturnService`, `ReturnFigures`, `CreditNoteService`, `MoneyBackService`. Screens: Return goods, Returns to suppliers, Money back from a supplier. Plan agreed with the user on 2026-12-29/30.

### Tables (schema `purchase`, all append-only)
- `goods_return`: number `MAIN/G2627/000001` (G = goods) per branch and financial year, save key, both parties as they were, totals, note. A wrong one is taken back whole by one opposite row (`corrects_id`).
- `goods_return_line`: a tagged piece (`TAG`), pieces of a bill line without a tag (`UNTAGGED`), or pieces on the bill that never came (`MISSING`). The weight off the scales, the expected weight, the share, what was agreed, the reason.
- `goods_return_print`: every print; from the second on the paper says "Reprint, copy N".
- `credit_note`: the SUPPLIER's note as on their paper. One valid note per return; withdrawing is a row too.
- `money_back`: number `MAIN/M2627/000001`, one mode, reference as for payments. Its own table: the previous version would count a new kind of `payment` as money going OUT.
- `account_entry` gets the kinds `RETURN` and `MONEY_BACK`. `valid_return_line` is the one place that says which lines count.

SECURITY DEFINER triggers write the numbers, shares, book weights, the tag's status, its movement and the account row, and check the roles.

### What can go back
| Case | Rule |
|---|---|
| A tagged piece of a bill, in stock, in this branch | Its share of the bill. The tag becomes `SENT_BACK` |
| Pieces of a bill line without a tag, also of a line closed before | Their share by net weight. The bill then shows them as returned, not closed |
| Pieces that were on the bill and never came | The same share, a reason is required. No goods move: the paper calls it a short-supply claim, the summary names it apart |
| A piece with this supplier and no bill (imported, tagged by hand) | Goods AND GST are typed; 0 is allowed for GST, and needed when the supplier has no GSTIN |
| Sold, removed, sent back already, no supplier, another supplier, in another branch | Refused, saying why |
| Its bill was entered at another branch | Refused: transfer the piece there first, the account of that bill goes down there |
| A cancelled bill | Refused |

One return holds pieces of several bills of ONE supplier. One credit note belongs to one return, so for a supplier who sends one note per bill: one return per bill (the screen says so).

**Weight.** Every piece or lot is weighed gross. The tag's or bill's weight appears only after a weight is typed. More than 0.010 g per piece apart needs a reason, stands on the paper beside the weighed one, and its grams are in the evening summary. The supplier signs for the WEIGHED grams. The stock movement carries the tag's weight, so the books close at zero.

### Money: shares never drift
- **Goods:** a tag's stored `cost_amount`; for pieces without a tag the formula of step 1, moved to `purchase.goods_share`, which `guard_tag` uses too.
- **GST:** round(bill GST × goods returned so far, this piece included ÷ (goods + other charges)) − the GST of what went back before. "Before" is the FULL share, not a lower agreed sum; else the next piece would get what was refused for this one. A return taken back no longer counts, as if it was never made: later pieces get those paise again.
- **Not in it:** hallmarking, freight, their GST and round-off stay owed. If other charges had another GST rate, the split is an estimate: the GST can be lowered by hand with the reason, never raised.
- **Less than the share:** allowed with a reason, the GST falls in proportion, the loss is shown on the screen, the page and in the summary. More is refused by the database.

A simulation of 200,000 random bills, with and without other charges, returned in random order with takings back, had no paisa of difference. A test does the same through the API.

Bill R: 17.247 g, goods 1,09,999.00, hallmarking 500.00, GST 3,314.97. All back: GST 3,299.97, and 15.00 stays with the hallmarking.

| Piece | Net g | Goods | GST | Credit |
|---|---:|---:|---:|---:|
| 1 | 4.120 | 26,276.79 | 788.30 | 27,065.09 |
| 2 | 5.350 | 34,121.57 | 1,023.65 | 35,145.22 |
| 3 | 7.777 | 49,600.64 | 1,488.02 | 51,088.66 |
| **All** | **17.247** | **1,09,999.00** | **3,299.97** | **1,13,298.97** |

### Cases: the account
A minus is an advance. R without other charges: 1,13,298.97.

| Case | Result | Balance |
|---|---|---|
| Piece 1 back, R unpaid | R has 86,233.88 left | 1,13,298.97 → 86,233.88 |
| Piece 1 back, bill S (20,000) is due earlier | R first, S stays open | 1,33,298.97 → 1,06,233.88 |
| Piece 1 back, R already paid | An advance | 0 → −27,065.09 |
| The same, S of 20,000 open | Pays S, the rest is an advance | 20,000 → −7,065.09 |
| Piece 3, the supplier gives 48,000 for the goods | GST 1,440.00, credit 49,440.00, loss 1,648.66 | 1,13,298.97 → 63,858.97 |
| Piece 3 for 49,600.65 | Refused | unchanged |
| A piece without a bill, 12,000 typed | The earliest due first | −12,000 |
| Two people return one piece | The second is told who was first | once |

**Named money goes by account row.** `AccountSettler` found named money by a payment's id; a return with the same id would have taken the payment's bills. The suppliers' side now gives it `account_entry` ids, which no two kinds share. Tested with a payment and a return that are both 5000. Customers' accounts are untouched.

### Taking a return back
| Situation | What happens |
|---|---|
| Normal | An exact opposite with its own number and a reason: pieces in stock, account as before. It can't be taken back itself |
| The supplier paid the advance out meanwhile | Allowed. The shop owes that money again: a debt "Money back MAIN/M…" in the due list, which a payment can name |
| Their credit note is entered | Refused until the note is withdrawn with a reason |
| A HUID is in stock again under another tag | Refused, naming the tag; if it is in another branch, only that it is |
| Pieces of a closed line | They are closed again: the closing was never undone |

**Cancel, close, tag.** A bill with a valid return can't be cancelled. Closing a line counts returned pieces in what is left. Tagging counts them in pieces, weight AND cost, so the last piece still takes the exact rest. Taken back, they count no longer. Tagged + closed + returned + left always explains every piece on the bill's page.

### Money back from the supplier
Never more than the advance the supplier holds, over all branches, worked out again under the supplier's lock. A wrong entry is taken back by its opposite; no printed voucher in this step. Cash comes into the drawer through `DrawerSums` as `suppliers_in`, with its own "seen" in `cash.count` (D21); UPI, bank and cheque change no total.

**Section 186.** The one check of D24, `CashLimitCheck`. One person is one party record or one phone, as customer and supplier TOGETHER, in all branches: 50,000 in cash on their purchases plus 1,49,999.99 back is allowed, 0.01 more is refused, and so is more cash from them as a customer that day. All cash back out of one unbroken advance counts as one transaction, on all days together.

### Stock (D16, D20)
Status `SENT_BACK`; movements `SENT_BACK` and `BACK_VOID` ("RETURN" stays free for customers, D28). A tag gets the status only from a return that names it. Its HUID is free: the same piece may be bought again under a new tag.

| Place | A piece that went back |
|---|---|
| Stock count | Went back while it is open: Left, with the return's number. Scanned before: Left; scanned after: Unexpected. Taken back during the count: To check |
| Stock list, tag page, movements | "Back at the supplier"; the page names the return |
| Counter, held bills, labels, transfer, removing, editing | Refused as not in stock |
| Estimates | Left out: "it went back to the supplier" |
| HUID search | Free again |
| "Untagged for 7 days", bill lists | Returned pieces are no longer untagged |

### Locks
| Action | Order |
|---|---|
| Return, taking back | branch (shared) → **supplier** → tags by id → bill lines by id → G series |
| Money back | branch (shared) → supplier → cash locks → M series |
| Posting a sale | branch → customer → cash locks → tags by id |
| Correcting a tag's weight, tagging | tag → its bill line |
| Cancel | **supplier** → the bill's lines (step 2 had it the other way round) |
| Transfer, label | tag |

For everybody: branch → supplier or customer → cash locks → tags by id → bill lines by id → number series.

**Two traps.** A return of untagged pieces holds the supplier and waits for a line, so cancelling had to take the supplier first; that is safe, a bill's supplier never changes. And a return row never names the bill line of a TAGGED piece: the foreign key would lock that line, while a weight correction holds it and may wait for our tag. `guard_tag` locks its line `FOR NO KEY UPDATE`, which lets foreign keys pass. Tested: a return beside a sale, a weight correction, a transfer, a label, a cancel, a closing, tagging, and a second return.

### The credit note, and what the CA must confirm
Under GST the supplier issues the credit note (section 34 CGST). Ours says "This is not a GST credit note." So a return WAITS: the list shows the oldest first, with days. The note is entered once with number, date, taxable amount and GST; a difference from ours is shown, never corrected by itself. The same number on two returns is allowed and marked. A supplier without a GSTIN gives no GST note: the list asks for a written confirmation (a number or a date), GST 0.

CaratFlow does not decide when input tax is reversed. **Assumptions, all in this place, read on 2026-12-30 in commentaries, not in the law itself:**
1. A supplier may declare a credit note until 30 November after the financial year of the supply, or until their annual return if that is earlier. (From general knowledge, not from the pages below.)
2. The supplier's tax goes down only if the buyer reversed the input tax (section 34(2), changed by the Finance Act 2025, in force since 1 October 2025).
3. Sections 15, 34 and 54 were amended again from 1 November 2026. What that changes for returned goods must be read by the CA.
4. The paper that must travel with the gold: a delivery challan is named by commentaries; e-way bill rules for gold differ by state. Our paper claims to be neither.
5. All cash back from one advance is one transaction for section 186.
6. After a return of a paid bill, does the shop owe interest or reversal before the note comes? The 30 days of the reminder are our own number, no legal limit.

Read: TaxGuru (amendments from 1 October 2025 and from 1 November 2026), Busy (purchase returns and e-way bills), ClearTax (e-way bill for gold).

**For the jeweller:** does a supplier send one note per bill or per return? Is wastage or making kept back when a piece goes back, as a fixed part? Do pieces go back for repair or exchange, without money? Is 0.010 g per piece the right limit for a lot?

### Rights
| | OWNER | ADMIN | MANAGER | CASHIER | AUDITOR |
|---|:-:|:-:|:-:|:-:|:-:|
| Send goods back, take a return back, print the paper, enter or withdraw a credit note, money back (`purchase.return`) | ✓ | ✓ | ✓ | | |
| See returns, credit notes, money back (`purchase.view`) | ✓ | ✓ | ✓ | | ✓ |

This branch's returns only. The triggers check the roles too.

### What a dishonest manager could still do
| Trick | What makes it visible, and to whom |
|---|---|
| "Return" a piece and sell it for cash | The same evening's line to the owner; no credit note after 30 days; the supplier still asks for the money |
| **Keep the tenth ring and claim it never came** | Its own line the same evening ("claimed as never received"), with a reason on the page. The supplier must agree and send a note. If they do, nothing here can prove it: ask the supplier |
| Agree on less than the share and split the difference | The loss, on the summary's line and on the page |
| Invent a credit note's number | Who returned and who entered it; a number used twice is marked. Only the supplier's GST data proves it |
| Take cash back and record nothing | The advance stays in "What is due", and the supplier says it was paid |
| Record cash back as UPI | Only the bank statement shows it |

**Still hidden:** a typed weight that never was on the scales, a lighter or impure piece put in place of the real one, a supplier who plays along, a missing signature nobody looks for.

### Evening summary (content version 7)
Kinds `SUPPLIER_RETURN`, `CREDIT_NOTE` and `SUPPLIER_MONEY_BACK`, each told once. "Needs attention": every return with number, pieces, weight, amount and who, plus the grams that differ and the loss; every claim of short supply apart; every return taken back; a note that differs or was withdrawn. The day: notes entered, money back per mode. **Without a credit note for 30 days or more: ONE line** with how many, their sum and the oldest in days, linked to the list, never one per return. No supplier's name and no typed reason.

In the message: the drawer, a count's missing pieces, returns as one line, voids, cash to suppliers, payments taken back, the rest.

### The previous version on migration 135
It starts and works (tested: its own test suite on the new schema without a failure, and the real program started and signed in).
- **A returned piece** shows the bare code `TAG_STATUS_SENT_BACK` and can't be sold. In a count it is "moved out"; scanned, it answers "found" but ends as "left".
- **Accounts:** the balance is right, but a return pays the earliest due instead of its own bill.
- **Money back in cash:** its closing is over by that amount, the new version's next one short by it. So close the day with the new version.

### Idea, not built: "Move to the right line"
For a piece tagged from the wrong line. Only to another line of the SAME bill, only while it is in stock and was never sold, transferred or returned, by OWNER or ADMIN, with a reason and an attention line. Category, purity and cost come from the new line, its weight must fit there, and the label counts as out of date. What a thief could do with it: declare a 22K ring as 18K, put an 18K ring in its place and keep the 22K one; the trace is a 22K line one piece short. Letting removed tags count no longer would be worse: remove a ring, pocket it, tag a cheaper one instead.

### Known limits
- Fine gold balance is step 4; customers' returns are D28; no e-way bill, no GST return, no goods on approval.
- A return line can't say which tax rate other charges had.

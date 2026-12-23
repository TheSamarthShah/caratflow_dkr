# O2 progress: read-only backup login + encrypted off-site copy (WIP)

Branch `o2-offsite`. This is a hand-over note so the work can continue in a new session. Delete this file when O2 is merged.

## 1. The goal (as asked)
The backup job may only read, and every night an encrypted copy leaves the server. Plus one small void fix.
Claude Code only, no Codex. No secrets in the repo, in logs, or on a command line that `ps` / `docker inspect` can show, where avoidable (and say where it can't be avoided).

### A. Void fix (own commit, first): DONE
When a refund's reference was missing, F4 put the cursor in the first row and no text said what was wrong.

### B. Read-only backup login
1. Role `caratflow_backup`: owns nothing and has no other rights. PUBLIC has no CONNECT (D17), so CONNECT is granted on the control DB, on every client DB and on every DB that `client create` makes later.
2. Password from `BACKUP_DB_PASSWORD` (.env), set by `migrate` like `caratflow_app`'s, with the same length and placeholder checks. The backup service no longer gets the owner password. Restore still uses the owner login, passed for that one run only.
3. Proof: a full backup and restore with this login works, also for a client created afterwards. The login can't INSERT, UPDATE, DELETE, create or drop, and can't read `pg_authid`. The API refuses to start on it.
4. A control migration adds the refresh-session reason `RESTORED`. restore.sh uses it instead of `EXPIRED`, and still works on a backup made before that migration.

### C. Off-site copy
5. A second compose service, `offsite`, with the official restic image pinned by version and digest. It mounts the backups read-only, starts after a good local backup and uploads encrypted, to any S3-compatible target set in .env. The docs default is AWS S3 Mumbai (ap-south-1), because Companies (Accounts) Rules rule 3(5) wants the daily backup on servers in India. Rewrite `docs/ops/offsite-options.md` with current prices from the providers' own pages. When it is not configured, the service says "off-site is OFF" clearly and everything else keeps working.
6. Someone who takes over the server must not be able to delete the off-site copies. That means versioning, Object Lock, and an access key that can't delete versions or change the lock. The docs give the exact bucket settings and the smallest IAM policy as text, and explain restic locks, forget and prune under this setup: how long old data stays and what it costs.
7. Failures reach a person. An optional ping URL is called after each good local backup and each good off-site backup, and an outside monitor alerts when the pings stop. The ping carries no names, data or secrets.
8. Once a month, `restic check` reads part of the data back. A runbook page takes a new empty server with only .env and the off-site copy to a working shop.
9. A drill on a throwaway S3 server in Docker (own project name, ports and volumes, removed afterwards) covers: upload, repeat, wrong password, network cut during the upload, target full or refused, a key that can't delete, and a full restore from the off-site copy alone (sign in, open a posted and a VOID bill, read a PAN), with times. No real cloud account and no real keys.

### The owner's 6 changes to the plan (approved with these)
1. **Explicit read grants instead of `pg_read_all_data`.** Use global default privileges without `IN SCHEMA` (SELECT on tables, SELECT on sequences, USAGE on schemas) to `caratflow_backup`, plus grants for what exists today. A new schema is then covered with no extra line, so AGENTS.md needs no new rule. Confirm this on PG 18, test a schema created after the migration, and say in a comment that the defaults hold only for objects the owner login creates.
2. **Secrets:** .env stays the ONE file the owner keeps. Use compose secrets sourced from the environment (`secrets: x: environment: VAR`), not separate secret files. Check that `docker inspect` doesn't show them and that restic and backup can read them. If that doesn't work, stop and say so.
3. **`OFFSITE_DISABLED=yes`** makes the service healthy, with a daily "off-site is OFF" log line, so `docker compose up --wait` works on test servers. Repository unset without that setting = unhealthy (a forgotten setup).
4. **Pings:** a failed or slow ping never fails or delays a backup (short timeout, logged without the URL). The off-site ping is sent only when the newest uploaded backup is under 26 h old.
5. **Hidden data:** Object Lock 30 days, but the lifecycle deletes old versions only after 90 days. Give the cost of both. The runbook gets a check every 3 months from another PC with a separate read-only key: list the snapshots and restore one.
6. The drill's full restore uses only a copy of the drill's .env and the off-site copy, in an empty folder with a fresh checkout. If MinIO has no maintained image, use another S3 server with Object Lock and say which.
- `keep-yearly 8` stays in .env. Mark it in the docs as an **open CA question**: how many years of books must be kept, and may customers' data be kept that long?

## 2. Done

### Commit "Void panel: F4 puts the cursor in the refund cell that is wrong and says why"
- `cf-grid.focusFirstError()` (+ `CfGridApi`, spec `grid-focus-error.spec.ts`, docs/cf-ui-design.md).
- The void panel focuses the first error cell and lists each refund error as text (`VOID_REFUND_ROW_ERROR`, control seed 027).
- ng test, ng lint, ng build and ng build cf-ui were all green at that commit.

### B: backup login (code done, unit-tested)
- `Database/Control/Scripts/008_BackupRole.sql`:
  - creates the role `NOLOGIN NOINHERIT CONNECTION LIMIT 3` (no other attributes);
  - grants CONNECT, plus USAGE/SELECT on all existing schemas, tables and sequences;
  - sets global default privileges;
  - carries the comment about owner-created objects.
- `Database/Client/Scripts/117_BackupRole.sql`: the same for each client DB. Existing DBs get it from `migrate clients`, new ones from `client create` (it runs all scripts), and old restored backups from the `migrate` that follows a restore.
- `Database/Control/Scripts/009_RefreshSessionRestored.sql`: the revoked_reason CHECK now includes `RESTORED`.
- `DatabaseLogins.cs`:
  - `BackupRole`;
  - the shared `CheckPassword` + `SetLoginPasswordAsync` (SCRAM verifier);
  - `EnsureBackupLoginAsync`, which also refuses a password equal to the owner's or the app's.
- `CaratFlowCli.cs`: `Database:BackupPasswordFile` (a compose secret file). If set but empty/missing → exit 2 with a message. `migrate control` sets the password.
- `AppRoleCheck.cs`: refuses an app login that is a member of any role, and names the backup login explicitly.
- `RefreshTokenService.cs`: `SessionRevokeReason.Restored`.
- Tests: `BackupRoleTests.cs` (33 cases) and `PostgresFixture` (backup login, `Pooling=false` because of CONNECTION LIMIT 3). Last run: BackupRoleTests 33/33, AppRoleTests and RefreshTokenTests green.
- `ops/backup/backup.sh`:
  - runs as `PGUSER=caratflow_backup`;
  - takes the password from `/run/secrets/backup_db_password` into a pgpass file in a tmpfs;
  - pre-checks CONNECT on each DB;
  - sends a ping at the end.
- `ops/backup/restore.sh`:
  - `--owner-password-stdin`;
  - refuses the backup login;
  - uses `RESTORED` if the constraint allows it, else `EXPIRED` (backups made before 009).
- `docs/decisions.md` D17: backup login section added (rights, why not pg_read_all_data, defaults, how DBs get it, API refusal).

### C: off-site (code done, drill partly run)
- `ops/offsite/offsite.sh`:
  - modes: schedule | now | check [n/m] | restore [snapshot] | restic …;
  - checks checksums before upload, uploads with `restic backup -v` and the snapshot time = the backup's own time;
  - forget (keep daily/monthly/yearly from .env), weekly prune, monthly `check --read-data-subset n/12`;
  - fresh-only ping (< `OFFSITE_MAX_AGE_HOURS`, default 26);
  - repository init on exit 10, clear message on exit 12 (wrong password).
- `ops/offsite/healthcheck.sh`: disabled → healthy; unset → unhealthy; failed check or no upload under 26 h → unhealthy.
- `ops/lib/ping.sh`: busybox wget, `timeout 15` / `-T 10`, never fails the caller, logs without the URL.
- `docker-compose.prod.yml`:
  - migrate gets the backup secret;
  - backup runs without the owner password, with secrets, a tmpfs and `depends_on: migrate`;
  - new `offsite` service: `restic/restic:0.20.0@sha256:93999df80d4ac6cb148e82d2ef1fe6a81996f17ff535e772723538211b31555a`, backups mounted `:ro`, its own network and state volume;
  - top-level `secrets:` with an `environment:` source.
- `.env.example`: `BACKUP_DB_PASSWORD`, `BACKUP_PING_URL`, `OFFSITE_*` with comments, including the CA question on keep-yearly.
- Drill tooling in `ops/drill/`:
  - `drill.sh`, phases setup, seed, local, offsite, attacks, ping, fresh-restore, teardown;
  - `s3.compose.yml` (SeaweedFS);
  - `app.override.yml`;
  - `api.mjs` (seeds/verifies bills and the PAN through the API);
  - `pan-check.cs` (decrypts a PAN with the .env keys; not yet run).

## 3. Half done
- **Drill:** the setup, seed, local and offsite phases ran once (results below).
  - The network-cut test was then rewritten: it waits for "uploading daily/…" in the log, cuts the network 1 s later, and uses an 800 MB fake folder named `<today>_9999` with a time 30 h ago, which is forgotten and removed afterwards.
  - The second run stopped in `local` right after the first backup. Likely cause: `set -o pipefail` + a `grep` with no match in `app logs backup | grep -E "dumped|complete|ping"`, which kills the script under `set -e`. Fix: add `|| true` to such log greps. Not verified.
- The `restore.sh` header comment still says only `caratflow_app`'s password is set by migrate. It should mention both.

## 4. Left to do
1. Fix the drill (above). Run `drill.sh <empty dir> setup seed local offsite attacks ping`, commit, then run `fresh-restore teardown`. The fresh restore clones the branch, so it must be committed. Collect the times.
2. Rewrite `docs/ops/offsite-options.md`:
   - AWS S3 ap-south-1 as the default. Rule 3(5) applies to **companies** only, not proprietorships or partnerships.
   - Prices (below).
   - Exact bucket settings:
     - Object Lock enabled at creation, default retention COMPLIANCE 30 days;
     - versioning (automatic with Object Lock);
     - Block Public Access all on, Object Ownership BucketOwnerEnforced, SSE-S3;
     - bucket policy denying `aws:SecureTransport=false`;
     - lifecycle: NoncurrentVersionExpiration 90 days, ExpiredObjectDeleteMarker, AbortIncompleteMultipartUpload 7 days.
   - The smallest IAM policy for the server key:
     - Allow `s3:ListBucket` and `s3:GetBucketLocation` on the bucket;
     - Allow `s3:GetObject`, `s3:PutObject` and `s3:DeleteObject` on `bucket/*`;
     - explicit Deny `s3:DeleteObjectVersion`, `s3:PutObjectRetention`, `s3:PutObjectLegalHold`, `s3:BypassGovernanceRetention`, `s3:PutBucket*`, `s3:DeleteBucket*`, `s3:PutLifecycleConfiguration` and `s3:PutBucketObjectLockConfiguration`.
   - A read-only key: ListBucket, GetBucketLocation and GetObject only, used with `restic --no-lock`.
   - restic behaviour:
     - lock files, forget and prune deletes only add delete markers;
     - stale locks: `restic unlock`;
     - an attacker can hide data (delete markers) or PUT garbage over a key (a new version). The admin key removes the markers or copies the old version back.
   - Data stays at least 30 days (lock) and up to 90 days after it becomes noncurrent (lifecycle).
   - A budget alarm, since AWS has no quota.
   - The CA question on keep-yearly 8 (Companies Act s.128(5): 8 years, versus the DPDP Act's "no longer than needed").
3. New `docs/ops/offsite-restore.md`:
   - an empty server: fresh checkout + .env;
   - `docker compose run --rm --no-deps -v ./backups:/restore offsite restore`;
   - `docker compose up -d --wait db`;
   - the restore command: `grep '^POSTGRES_PASSWORD=' .env | cut -d= -f2- | docker compose -f docker-compose.prod.yml run --rm -T --no-deps -e PGUSER=<owner> --entrypoint /bin/sh backup /ops/restore.sh --owner-password-stdin /backups/daily/<folder>`;
   - `docker compose up -d`, then the checks;
   - delete-marker recovery with the admin key;
   - the 3-monthly check from another PC with the read-only key.
4. Update `docs/ops/backup-restore.md`: the backup login, the restore command with the owner password on stdin and `--no-deps`, off-site, pings. Remove "Off-site copy: not set up yet".
5. Final checks: `dotnet test` (full), `ng test`, `ng lint`, `ng build`, `ng build cf-ui`, `git diff --stat`.
6. Final report:
   - the manual to-do list: AWS account/bucket, IAM users (server key, read-only key, admin with MFA kept off the server), the outside monitor's checks (e.g. a heartbeat service), the .env values, a password-manager copy of .env, the image registry login;
   - what was not tested: real AWS IAM evaluation, lifecycle expiry, a real monitor, real 30/90-day timings.

## 5. Findings (verified)
- **PG 18.7:** a member of `pg_read_all_data` CAN read `pg_authid` / `pg_shadow` (SCRAM verifiers), hence explicit grants. Global default privileges (no `IN SCHEMA`) cover a schema, table and sequence created later by the owner. Verified, also in BackupRoleTests (`later_bk`).
- **Compose secrets from the environment** (Compose v5.7, Docker 29.9):
  - each appears as `/run/secrets/<name>`, mode 0444, readable by root and by the app's non-root uid;
  - the value is **not** in `docker inspect`;
  - an **empty** variable gives **no file**;
  - an **unset** variable makes that container fail to start. So every secret variable must be present in .env, even if empty (that is why `.env.example` lists them all).
- **Still visible:** the owner and app passwords remain in the environment of `migrate` / `api` (connection strings, as before O2). The ping URL is briefly visible in `ps` inside the container while wget runs: busybox wget can't read the URL from a file, and neither image has curl.
- **restic 0.20.0:** exit 10 = no repository, 12 = wrong password, 3 = incomplete snapshot (treated as a failure). It reads `RESTIC_PASSWORD_FILE` and `AWS_SHARED_CREDENTIALS_FILE`. The image has busybox wget and timeout.
- **MinIO community** has no maintained image any more (repo archived, images stopped in 2025). The drill uses **SeaweedFS 4.59** (`chrislusf/seaweedfs:4.59@sha256:99e4fa17c0e5e449e75faa67957a6216b4c342f9c5ab868474c25d5f028c3aef`), with Object Lock COMPLIANCE, versioning and per-bucket identity actions. In a manual probe:
  - the writer key could only create delete markers;
  - version delete, bypass, shortening retention, lock config, suspending versioning and deleting the bucket were all AccessDenied;
  - even the admin can't delete a COMPLIANCE-locked version;
  - removing the delete markers brings everything back;
  - restic init, backup, forget --prune and check all work.
- **The aws-cli image** used by the drill: `amazon/aws-cli@sha256:fb403a66a6ff9d8b166a20c18e6904b04aa25fcf8f27ce748752dcffece394f7`. botocore rejects host names with `_`, so use the compose service name.
- **Git Bash on Windows:**
  - set `MSYS_NO_PATHCONV=1` for docker arguments;
  - use `pwd -W` for mount paths;
  - strip `\r` from openssl output.
- **AWS prices for ap-south-1** (official price-list API, publications of Dec 2026, excluding GST):
  - S3 Standard $0.025/GB-month for the first 50 TB, then $0.024 and $0.023;
  - PUT/COPY/POST/LIST $0.005 per 1,000 and GET $0.004 per 10,000;
  - internet egress $0.1093/GB for the first 10 TB beyond the global free tier, then $0.085, $0.082 and $0.080.
- **Alternatives** (providers' pages, Dec 2026):
  - DigitalOcean Spaces: $5/month for 250 GiB + 1 TiB transfer, a Bangalore region, Object Lock not documented;
  - Akamai/Linode: $0.02/GB, $5/month for 250 GB, regions in Chennai and Mumbai, Object Lock available, versioning on E2/E3 only;
  - GCS Mumbai: price not confirmed;
  - Wasabi: $7.99/TB with a 90-day and 1 TB minimum, no India region.
- **Rough cost estimate (to verify in the doc).** D = the size of one backup set. Live repository ≈ up to 34·D (14 + 12 + 8 snapshots, worst case with little dedup of compressed dumps). Hidden noncurrent data ≈ 90·D with a 90-day lifecycle (≈ 30·D with 30 days).
  - D = 1 GB: ≈ 124 GB ≈ $3.10/month (90 days) vs ≈ 64 GB ≈ $1.60/month (30 days).
  - D = 100 MB: ≈ $0.31 vs $0.16.
  - Requests and the monthly check's download (1/12 of the repository) stay within cents or the free tier.

## 6. Test results so far
- **dotnet:** BackupRoleTests 33/33, plus AppRoleTests and RefreshTokenTests, green after the pooling fix. The full suite has not been run since B/C.
- **ng test / lint / build:** green at the void-fix commit. Not rerun since (B/C changed no UI code).
- **Drill run 1** (throwaway containers, demo data):
  - setup: S3 server + bucket 11 s, image build 5–16 s, db + migrate + api 11–26 s. The migrate log shows both login passwords set.
  - seed: a posted bill (net 55,113) and a VOID bill (net 80,140) via the API, plus a party with a PAN.
  - local:
    - first backup under 2 s as `caratflow_backup`;
    - a client created later was backed up (2 s);
    - as `caratflow_backup`, pg_authid, DELETE, CREATE TABLE and DROP DATABASE were all refused;
    - 0 O2 secrets found in `docker inspect` of any drill container.
  - offsite:
    - first upload 7 s (with init); prune; check 12/12 OK;
    - repeat (backup + upload) 14 s;
    - wrong password refused in 2 s;
    - target full (bucket quota) refused in 2 s (Access Denied);
    - wrong secret key failed in 1 s;
    - afterwards the service uploaded by itself.
  - The network-cut test in run 1 was flawed: the cut came before the upload started. It has been rewritten, not yet rerun. The off-site ping was correctly withheld for a 30 h old backup.
- **Not yet run:** attacks phase (in the drill), ping phase, fresh-restore phase, pan-check.cs.
- All drill containers, networks, volumes and the drill image were removed (teardown: 0 left).

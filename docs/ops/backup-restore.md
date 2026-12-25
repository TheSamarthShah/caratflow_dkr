# Backup and restore runbook (O1, O2)

One page for the person who runs a client's server. Scripts: `ops/backup/`, `ops/offsite/`. Services: `backup` and `offsite` in `docker-compose.prod.yml`. Restore from the off-site copy alone (new server): [offsite-restore.md](offsite-restore.md).

**Before any command on this page**, in the checkout's folder (again in every new shell):
```sh
export COMPOSE_FILE=docker-compose.prod.yml
```
A checkout has two compose files: `docker-compose.yml` is the developer's stack. Without this line every `docker compose` command below would act on the wrong one.

## Who does what
- **`backup`** runs as **`caratflow_backup`**, a login that may only read.
  - It has CONNECT and SELECT on every database. It can't write, can't create or drop anything, and can't read the password hashes in `pg_authid`. The API refuses to start with it.
  - Its password is `BACKUP_DB_PASSWORD` in `.env`. `migrate` sets it on every run, as it does for `caratflow_app`.
  - The service gets it as a compose secret file, not as a variable, so `docker inspect` doesn't show it. The backup service no longer has the owner password.
- **`offsite`** (restic) reads the local backups **read-only** and uploads each new complete one, encrypted, to an S3 bucket ([offsite-options.md](offsite-options.md)). It has its own network, with no route to the database.
- **Restore** needs the owner login. Its password is passed in for that one run only (below).

## Before you update an existing shop to this version (O2)
O2 adds these lines to `.env`. Copy them from `.env.example` **before** `docker compose pull` / `up`:

| Variable | Needs a value? |
|---|---|
| `BACKUP_DB_PASSWORD` | **Yes.** `migrate` refuses an empty value (exit 2), and then the API doesn't start either. At least 16 characters, different from `POSTGRES_PASSWORD` and `APP_DB_PASSWORD`: `openssl rand -base64 24`. |
| `BACKUP_PING_URL`, `OFFSITE_PING_URL` | No, but without them nobody is told when backups stop. |
| `OFFSITE_RESTIC_PASSWORD`, `OFFSITE_ACCESS_KEY_ID`, `OFFSITE_SECRET_ACCESS_KEY` | Only with off-site on. The restic password: `openssl rand -base64 32`, and a copy in the password manager. |
| `OFFSITE_REPOSITORY`, `OFFSITE_REGION` | `OFFSITE_REPOSITORY` only with off-site on. `OFFSITE_REGION` defaults to `ap-south-1` in `.env.example`. |
| `OFFSITE_DISABLED` | `yes` on a server that deliberately has no off-site copy (test servers). Otherwise empty. |
| `OFFSITE_KEEP_DAILY`, `OFFSITE_KEEP_MONTHLY`, `OFFSITE_KEEP_YEARLY` | No (defaults 14, 12, 8). |

- **The line itself must be there, even when empty** (`OFFSITE_PING_URL=`), for the six secret variables: `BACKUP_DB_PASSWORD`, `BACKUP_PING_URL`, `OFFSITE_RESTIC_PASSWORD`, `OFFSITE_ACCESS_KEY_ID`, `OFFSITE_SECRET_ACCESS_KEY`, `OFFSITE_PING_URL`.
  - A missing line **stops the container that uses it from starting**: "environment variable … required by secret … is not set".
  - `migrate` uses `BACKUP_DB_PASSWORD`, and the API waits for `migrate`, so that line missing means the **shop doesn't start**.
  - `docker compose config` does not catch this. `docker compose up` does.
- The backup service no longer gets the owner password, and nothing else in `.env` changes.

## What is backed up, and what is NOT
- **Backed up, every night at `BACKUP_AT_IST` (default 02:30 IST):** the PostgreSQL roles (without their database-login passwords), the control DB `caratflow_control` and every client DB listed in `control.client`. Each database is one `pg_dump -Fc` file. The files go to `BACKUP_DIR/daily/<YYYY-MM-DD_HHMM>/`, and the month's first backup is also kept in `monthly/<YYYY-MM>/` (hard links). Retention: 14 daily and 12 monthly backups.
- **A folder whose name has no leading dot is a whole backup.** A backup is written under `.tmp-…`. It is renamed only after every dump is complete, can be read back (`pg_restore --list`) and is checksummed (`SHA256SUMS`). A failed run leaves nothing.
- **NOT in the backup: the keys in `.env`.** These are `PAN_ACTIVE_KEY_ID`, `PAN_KEY_n`, `PAN_HMAC_KEY`, `CLIENT_CODE`, `JWT_SIGNING_KEY` and the passwords.
  - **Without the same `PAN_KEY_n`, `PAN_HMAC_KEY` and `CLIENT_CODE`, every PAN in a restored database is unreadable for good.** The last 4 digits still show, but nobody can decrypt the rest and nobody can search by PAN. The keys derive per-client keys from the client code (D7).
  - Keep a copy of `.env` away from the server and away from the backups: a password manager, or a sealed printout in the owner's safe. The rest of `.env` can be made new.
  - The keys are kept apart on purpose: a stolen backup then has no readable PAN. It still holds everything else (next section).

## A backup file is as sensitive as the live database
- **The control DB dump** holds every staff login with its **password hash** (`control.client_login`, PBKDF2) and the **hashes of the open refresh tokens** (`control.refresh_token`, SHA-256).
  - A copy lets anyone try to crack weak staff passwords offline, at leisure. A lockout or a password change on the live server does not stop that.
- **Each client DB dump** holds every customer's name, phone, address, GSTIN and bills, and the encrypted PANs with their HMACs.
- **So handle a backup like the database itself:**
  - **On the server:** `BACKUP_DIR` and everything in it belongs to root, folders `700` and files `600`. `backup.sh` makes them so and checks this on every run. Don't copy backups to a laptop, a USB stick or a mail.
  - **Off-site:** only encrypted before upload, by restic ([offsite-options.md](offsite-options.md)).
  - **Old copies:** delete them when they are no longer needed.
- **If a backup was exposed:**
  - Make every staff user change their password.
  - End all sessions: restore.sh's step, or sign everyone out.
  - Treat the customer data as leaked. Under the DPDP Act the client may have to tell the Board and the people affected.
- **Check the rights by hand:** `sudo ls -lan BACKUP_DIR BACKUP_DIR/daily BACKUP_DIR/daily/<folder>`. You should see `drwx------ 0 0` and `-rw------- 0 0`.

## Is it working?
- `docker compose ps backup` shows **healthy** while the newest complete backup is at most 26 hours old. **Unhealthy** means one night was missed: read `docker compose logs backup`.
- A backup now: `docker compose run --rm backup now` (exit 0 = done, 75 = one is already running).
- A failed nightly run is tried again after 1 hour, up to 3 times.
- **Pings (the alarm):** set `BACKUP_PING_URL` and `OFFSITE_PING_URL` in `.env` to two checks of an outside monitor (healthchecks.io, Uptime Kuma push, Better Stack heartbeat, ...). Each check expects one call a day. The monitor alerts a person when the calls **stop**, whatever the reason: a failed backup, a dead container, a dead server. `docker compose ps` alone tells nobody.
  - The backup ping is sent after each good local backup.
  - The off-site ping is sent after a good upload, only if that backup is under 26 h old and the last monthly check passed.
  - A ping is a plain GET with no data. A failed or slow ping (15 s at most) never fails or delays a backup, and the URL is never logged.
- **Off-site:** `docker compose ps offsite` is healthy while the newest uploaded backup is under 26 h old.
  - `OFFSITE_DISABLED=yes` means deliberately off (test servers): healthy, with an "off-site is OFF" log line every day.
  - `OFFSITE_REPOSITORY` empty without that setting means a forgotten setup: unhealthy.
  - Upload now: `docker compose run --rm --no-deps offsite now`. List the copies: `docker compose run --rm --no-deps offsite restic snapshots`.
  - Once a month the service runs `restic check` and reads 1/12 of the data back (all of it once a year). A failed check makes it unhealthy and stops the off-site ping.
  - Every 3 months, check from another PC with the read-only key ([offsite-restore.md](offsite-restore.md) section 4).

## Restore (same server or a new one)
1. Put `docker-compose.prod.yml`, the whole `ops/` folder (a checkout of the release) and **the original `.env`** on the server. No local backup left? Use [offsite-restore.md](offsite-restore.md). `POSTGRES_USER` must be the same owner name as before, because the restored databases belong to it. Copy the backup folder into `BACKUP_DIR`.
2. Stop the app, but keep the database running: `docker compose stop api ui`. On a new server, run `docker compose up -d db` instead.
3. Restore with the **owner** login. The password goes in through stdin for this one run, so it never appears in `ps` or `docker inspect`. `--no-deps` keeps compose from starting `migrate` first:
   ```
   grep '^POSTGRES_PASSWORD=' .env | cut -d= -f2- | docker compose run --rm -T --no-deps \
     -e PGUSER=<POSTGRES_USER from .env> --entrypoint /bin/sh backup /ops/restore.sh --owner-password-stdin /backups/daily/<folder>
   ```
   - It refuses the backup login (`caratflow_backup`), which may only read.
   - It checks the checksums first.
   - It refuses, exit 3, changing nothing, if any of the databases already exists. To replace them, add `--overwrite-existing` (it drops them first).
   - It ends every sign-in session the backup brought back (reason `RESTORED`; `EXPIRED` for a backup made before that migration). The backup is the login state of its moment: a session signed out since, or a login disabled since, would otherwise be live again. Everybody signs in again.
   - Passwords are those of the backup's moment. A password changed or reset since the backup is back to the old one: have those users change it again, and disable again any login disabled since.
4. Start everything: `docker compose up -d`. `migrate` gives `caratflow_app` and `caratflow_backup` their passwords again and applies newer scripts (a backup from before O2 gets the backup login's rights here), then the API starts.
5. Check: sign in, open the newest posted bill, open a customer with a PAN.

Drill on throwaway containers, 23 Dec 2026, with the dev demo data and 1 posted bill:
- The restore took 11 s. Restore, then `migrate`, then a running API took 14 s.
- Sign-in, the posted bill MAIN/2627/000001 and the PAN (decrypted with the original keys, lookup HMAC equal) were all correct. With other keys the PAN was unreadable.
- A restore while the API was running and connected: its first request failed once (stale pooled connection). Hence step 2.

## NGINX (Ui/nginx.conf)
- **In place:**
  - gzip for js, css, json and svg, but not for `/api` (BREACH).
  - Fingerprinted files are cached for a year (`immutable`); `index.html` and the other files are `no-cache`.
  - A missing script is a 404, never index.html.
  - `nosniff`, `frame-ancestors 'none'` + `X-Frame-Options: DENY`, `Referrer-Policy: no-referrer`.
  - A request limit per address on `api/auth/login`, `refresh` and `password/expired`: 60 a minute, burst 40, then 429 (D14).
- **Proposed only, not switched on:**
  - **CSP.** A starting point: `default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; font-src 'self'; connect-src 'self'; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'`.
    - Angular puts inline styles on components, hence `'unsafe-inline'` for styles.
    - Try it first as `Content-Security-Policy-Report-Only` for a week of real use.
  - **HSTS.** `Strict-Transport-Security: max-age=31536000` is for a real certificate on a real host name only.
    - Start with `max-age=300`, raise it once nothing breaks.
    - Never use it on `localhost`/IP addresses or with a self-signed certificate. Never add `preload` unless the whole domain is HTTPS for good.

## Log sizes (disk)
- Every service in `docker-compose.prod.yml` has a log limit (`x-logging`: json-file, 3 files of 10 MB): at most 30 MB per service, **180 MB** for all six.
- The API also writes `/var/CaratFlow/logs/caratflowLogs.log` inside its container (`nlog.config`: 50 MB, 10 old files kept): at most **550 MB**.
- All together: under about **730 MB**. The database's own files and the backups are not logs and are not in this number.
- `POST api/common/client-log` (browser errors, open without sign-in): body at most 16 KB, 30 reports a minute per address, then 429. Fields are cut short and written on one line; tokens, passwords, PAN, phone and Aadhaar numbers, e-mail addresses and the page's query string are masked or left out.

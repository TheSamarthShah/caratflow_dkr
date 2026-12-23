# Backup and restore runbook (O1)

One page for the person who runs a client's server. Scripts: `ops/backup/`. Service: `backup` in `docker-compose.prod.yml`.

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
  - **Off-site:** only encrypted before upload (see `offsite-options.md`).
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
- Off-site copy: not set up yet (see `offsite-options.md`). Until it is, a lost disk loses the backups too.

## Restore (same server or a new one)
1. Put `docker-compose.prod.yml`, `ops/backup/` and **the original `.env`** on the server. `POSTGRES_USER` must be the same owner name as before, because the restored databases belong to it. Copy the backup folder into `BACKUP_DIR`.
2. Stop the app, but keep the database running: `docker compose stop api ui`. On a new server, run `docker compose up -d db` instead.
3. Restore:
   ```
   docker compose run --rm --entrypoint /bin/sh backup /ops/restore.sh /backups/daily/<folder>
   ```
   - It checks the checksums first.
   - It refuses, exit 3, changing nothing, if any of the databases already exists. To replace them, add `--overwrite-existing` (it drops them first).
   - It ends every sign-in session the backup brought back. The backup is the login state of its moment: a session signed out since, or a login disabled since, would otherwise be live again. Everybody signs in again.
   - Passwords are those of the backup's moment. A password changed or reset since the backup is back to the old one: have those users change it again, and disable again any login disabled since.
4. Start everything: `docker compose up -d`. `migrate` gives `caratflow_app` its password again and applies newer scripts, then the API starts.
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
- **Proposed only, not switched on:**
  - **CSP.** A starting point: `default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; font-src 'self'; connect-src 'self'; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'`.
    - Angular puts inline styles on components, hence `'unsafe-inline'` for styles.
    - Try it first as `Content-Security-Policy-Report-Only` for a week of real use.
  - **HSTS.** `Strict-Transport-Security: max-age=31536000` is for a real certificate on a real host name only.
    - Start with `max-age=300`, raise it once nothing breaks.
    - Never use it on `localhost`/IP addresses or with a self-signed certificate. Never add `preload` unless the whole domain is HTTPS for good.

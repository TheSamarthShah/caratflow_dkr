#!/bin/sh
# Restores ONE backup folder made by backup.sh into the PostgreSQL server at PGHOST (owner login):
# roles first, then the control DB, then each client DB, each with pg_restore --create (the database keeps its
# owner, settings and CONNECT grants).
#
#   restore.sh [--owner-password-stdin] <backup folder> [--overwrite-existing]
#
# It needs the OWNER login (it creates databases and roles); the backup service's own login, caratflow_backup, may
# only read and is refused here. O2: the owner password reaches this one run through stdin (--owner-password-stdin,
# its first line), never through an argument (`ps`) or a container variable (`docker inspect`):
#   grep '^POSTGRES_PASSWORD=' .env | cut -d= -f2- | docker compose -f docker-compose.prod.yml run --rm -T --no-deps \
#     -e PGUSER=<POSTGRES_USER> --entrypoint /bin/sh backup /ops/restore.sh --owner-password-stdin /backups/daily/<folder>
# PGPASSWORD in the environment still works for a run by hand.
#
# Safe by default: if ANY database of the backup already exists on the server, it stops before changing anything
# and names them. --overwrite-existing drops those databases first (their connections are closed): use it only
# when you mean to throw away what the server holds now.
#
# The restored control DB is the login state of the backup's moment: a session signed out or revoked since, or a
# password changed since, would be live again. So every restored refresh session is ended here (everybody signs in
# again, with the password they had then). A password changed after the backup must be changed again.
#
# Afterwards start the stack as usual (docker compose up -d): `migrate` gives caratflow_app and caratflow_backup
# their passwords again (APP_DB_PASSWORD, BACKUP_DB_PASSWORD: roles.sql holds no database-login passwords) and
# applies any newer migration scripts, which also grant caratflow_backup its rights on a backup made before O2;
# then the API starts.
# The PANs can be read only with the SAME Pan__* keys as when they were saved (not in the backup: .env).
#
# Exit 0 = restored, 1 = failed, 2 = bad command line, 3 = refused (a database exists, no --overwrite-existing).
set -eu

usage() { echo "usage: restore.sh [--owner-password-stdin] <backup folder> [--overwrite-existing]" >&2; exit 2; }
SRC=""
OVERWRITE=0
STDIN_PASSWORD=0
for arg in "$@"; do
  case "$arg" in
    --overwrite-existing) OVERWRITE=1 ;;
    --owner-password-stdin) STDIN_PASSWORD=1 ;;
    -*) usage ;;
    *) [ -z "$SRC" ] || usage; SRC=$arg ;;
  esac
done
[ -n "$SRC" ] || usage

log() { echo "$(date -u '+%Y-%m-%dT%H:%M:%SZ') restore: $*"; }
export PGHOST="${PGHOST:-db}" PGUSER="${PGUSER:?PGUSER (the owner login, POSTGRES_USER) is required}"
if [ "$PGUSER" = "caratflow_backup" ]; then
  log "refused: caratflow_backup may only read. Restore with the owner login: -e PGUSER=<POSTGRES_USER> --owner-password-stdin"
  exit 2
fi
unset PGPASSFILE # the backup service's file holds caratflow_backup's password, not the owner's
if [ "$STDIN_PASSWORD" -eq 1 ]; then
  IFS= read -r PGPASSWORD || true
  PGPASSWORD=$(printf '%s' "$PGPASSWORD" | tr -d '\r')
  export PGPASSWORD
fi
[ -n "${PGPASSWORD:-}" ] || { log "no owner password: pipe POSTGRES_PASSWORD into --owner-password-stdin"; exit 2; }
q() { psql -X -d postgres -At -v ON_ERROR_STOP=1 "$@"; }

# 1. The folder is a whole, unchanged backup.
[ -f "$SRC/COMPLETED" ] || { log "$SRC is not a complete backup (no COMPLETED file)"; exit 1; }
(cd "$SRC" && sha256sum -c -s SHA256SUMS) || { log "checksums do not match: the backup is damaged"; exit 1; }
CONTROL_DB=$(sed -n 's/^control_db=//p' "$SRC/MANIFEST")
CLIENT_DBS=$(sed -n 's/^client_dbs=//p' "$SRC/MANIFEST")
for db in "$CONTROL_DB" $CLIENT_DBS; do
  case "$db" in *[!a-z0-9_]*|"") log "bad database name in MANIFEST: '$db'"; exit 1 ;; esac
  [ -f "$SRC/$db.dump" ] || { log "missing $db.dump"; exit 1; }
done
log "backup $(sed -n 's/^created_ist=//p' "$SRC/MANIFEST") IST: $CONTROL_DB $CLIENT_DBS"

# 2. Refuse before touching anything when a database is there already.
EXISTING=""
for db in "$CONTROL_DB" $CLIENT_DBS; do
  if [ "$(q -c "SELECT 1 FROM pg_database WHERE datname = '$db'")" = "1" ]; then EXISTING="$EXISTING $db"; fi
done
if [ -n "$EXISTING" ] && [ "$OVERWRITE" -ne 1 ]; then
  log "refused: these databases exist on $PGHOST:$EXISTING"
  log "nothing was changed. To replace them, run again with --overwrite-existing"
  exit 3
fi

# 3. Roles. "already exists" for a role this server has (the owner, or caratflow_app on a reused server) is fine;
#    the ALTER ROLE lines after it still set its attributes and memberships.
log "roles"
psql -X -d postgres -q -v ON_ERROR_STOP=0 -f "$SRC/roles.sql" 2>&1 | grep -v 'already exists' || true

# 4. Databases: the control DB first (it lists the clients), then each client DB.
for db in "$CONTROL_DB" $CLIENT_DBS; do
  case " $EXISTING " in
    *" $db "*)
      log "dropping the existing $db (--overwrite-existing)"
      q -c "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '$db' AND pid <> pg_backend_pid()" >/dev/null
      q -c "DROP DATABASE \"$db\" WITH (FORCE)"
      ;;
  esac
  log "restoring $db"
  pg_restore --create --exit-on-error -d postgres "$SRC/$db.dump"
done

# 5. End every session the backup brought back, with reason RESTORED (control script 009). A backup made before
#    script 009 has a constraint without RESTORED: then EXPIRED, as before (`migrate` adds RESTORED afterwards).
REASON=EXPIRED
if [ "$(psql -X -d "$CONTROL_DB" -At -v ON_ERROR_STOP=1 -c "SELECT count(*) FROM pg_constraint WHERE conrelid = 'control.refresh_session'::regclass AND contype = 'c' AND pg_get_constraintdef(oid) LIKE '%''RESTORED''%'")" != "0" ]; then
  REASON=RESTORED
fi
ENDED=$(psql -X -d "$CONTROL_DB" -At -v ON_ERROR_STOP=1 -c "WITH s AS (UPDATE control.refresh_session SET revoked_at = now(), revoked_reason = '$REASON' WHERE revoked_at IS NULL RETURNING 1) SELECT count(*) FROM s")
log "ended $ENDED restored sign-in session(s) (reason $REASON): everybody signs in again"

log "done. Next: docker compose up -d (migrate sets the caratflow_app and caratflow_backup passwords and applies newer scripts)."

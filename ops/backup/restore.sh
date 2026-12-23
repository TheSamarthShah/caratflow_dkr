#!/bin/sh
# Restores ONE backup folder made by backup.sh into the PostgreSQL server at PGHOST (owner login):
# roles first, then the control DB, then each client DB, each with pg_restore --create (the database keeps its
# owner, settings and CONNECT grants).
#
#   restore.sh <backup folder> [--overwrite-existing]
#
# Safe by default: if ANY database of the backup already exists on the server, it stops before changing anything
# and names them. --overwrite-existing drops those databases first (their connections are closed): use it only
# when you mean to throw away what the server holds now.
#
# Afterwards start the stack as usual (docker compose up -d): `migrate` gives caratflow_app its password again
# (the backup holds no password hashes) and applies any newer migration scripts; then the API starts.
# The PANs can be read only with the SAME Pan__* keys as when they were saved (not in the backup: .env).
#
# Exit 0 = restored, 1 = failed, 2 = bad command line, 3 = refused (a database exists, no --overwrite-existing).
set -eu

usage() { echo "usage: restore.sh <backup folder> [--overwrite-existing]" >&2; exit 2; }
[ $# -ge 1 ] || usage
SRC=$1
OVERWRITE=0
if [ $# -ge 2 ]; then
  [ "$2" = "--overwrite-existing" ] || usage
  OVERWRITE=1
fi
[ $# -le 2 ] || usage

export PGHOST="${PGHOST:-db}" PGUSER="${PGUSER:?PGUSER (owner login) is required}" PGPASSWORD="${PGPASSWORD:?PGPASSWORD is required}"
log() { echo "$(date -u '+%Y-%m-%dT%H:%M:%SZ') restore: $*"; }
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

log "done. Next: docker compose up -d (migrate sets caratflow_app's password and applies newer scripts)."

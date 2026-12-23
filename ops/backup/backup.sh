#!/bin/sh
# One backup of this deployment (O1): the roles, the control DB and every client DB listed in control.client,
# each as pg_dump -Fc (custom format: compressed, restored with pg_restore). Runs in the `backup` compose service
# (postgres image of the SAME major version as the server) on the read-only login caratflow_backup (O2).
#
# Written to daily/.tmp-<stamp>-<pid>/ and renamed to daily/<stamp>/ only when every dump is complete, readable
# (pg_restore --list) and checksummed: a folder without the dot is a whole backup, never half of one.
# The first backup of each month is also kept under monthly/YYYY-MM (hard links: no second copy on disk).
# Keeps BACKUP_KEEP_DAILY daily (14) and BACKUP_KEEP_MONTHLY monthly (12) backups.
#
# A backup is as sensitive as the live database: the control DB holds every staff login's password hash and the
# hashes of the open refresh tokens, the client DBs every customer's data and the encrypted PANs. So the backup
# folder and everything in it is for its owner (root) only: 700 folders, 600 files, checked on every run.
#
# NOT in the backup: the PAN keys (Pan__*), JWT key and passwords of .env. Without the PAN keys the PANs of a
# restored database can't be read. Keep .env (or at least those keys) somewhere else, see docs/ops/backup-restore.md.
#
# Exit 0 = backup complete, 75 = another backup is running (nothing done), anything else = failed (nothing kept).
set -eu

ROOT=${BACKUP_ROOT:-/backups}
KEEP_DAILY=${BACKUP_KEEP_DAILY:-14}
KEEP_MONTHLY=${BACKUP_KEEP_MONTHLY:-12}
CONTROL_DB=${CONTROL_DB:-caratflow_control}
umask 077 # everything this script creates: owner only (700 folders, 600 files)

log() { echo "$(date -u '+%Y-%m-%dT%H:%M:%SZ') backup: $*"; }

# O2: the login is caratflow_backup, which may only READ (control script 008, client script 117). Its password comes
# from a compose secret file (BACKUP_DB_PASSWORD in .env), never from an environment variable that `docker inspect`
# shows. libpq reads it from a PGPASSFILE in this container's tmpfs, so it is no argument of any command either.
# PGPASSWORD still works for a run by hand.
export PGHOST="${PGHOST:-db}" PGUSER="${PGUSER:?PGUSER is required (caratflow_backup)}"
if [ -z "${PGPASSWORD:-}" ]; then
  PWFILE=${BACKUP_DB_PASSWORD_FILE:-/run/secrets/backup_db_password}
  [ -s "$PWFILE" ] || { log "BACKUP_DB_PASSWORD is empty or missing in .env: no backup possible"; exit 1; }
  PASSDIR=${BACKUP_TMPFS:-/run/backup}
  mkdir -p "$PASSDIR"
  export PGPASSFILE="$PASSDIR/pgpass"
  # host:port:db:user:password; '\' and ':' inside the password are escaped as the format wants.
  printf '*:*:*:*:%s\n' "$(head -n 1 "$PWFILE" | tr -d '\r\n' | sed 's/\\/\\\\/g; s/:/\\:/g')" > "$PGPASSFILE"
  chmod 600 "$PGPASSFILE"
fi

# The ping helper (ops/lib/ping.sh, mounted read-only); without it there is just no ping.
PING_LIB=${PING_LIB:-/ops-lib/ping.sh}
if [ -f "$PING_LIB" ]; then . "$PING_LIB"; else send_ping() { :; }; fi

# India has no daylight saving time: IST is always UTC+05:30, no time zone database needed.
ist() { date -u -d "@$(( $(date -u +%s) + 19800 ))" "$1"; }

mkdir -p "$ROOT/daily" "$ROOT/monthly"
# The top folder may have been made by Docker (755) or by hand, and files of an older version of this script may be
# group- or world-readable: take those rights away, every run.
chmod 700 "$ROOT" "$ROOT/daily" "$ROOT/monthly"
find "$ROOT" \( -perm -g=r -o -perm -o=r -o -perm -g=x -o -perm -o=x \) -exec chmod go-rwx {} + 2>/dev/null || true

# One backup at a time (the nightly one and one started by hand). mkdir is atomic. A lock older than 6 hours is
# left over from a killed run.
LOCK="$ROOT/.lock"
if ! mkdir "$LOCK" 2>/dev/null; then
  if [ -n "$(find "$LOCK" -maxdepth 0 -mmin +360 2>/dev/null)" ]; then
    log "removing a lock older than 6 hours"
    rm -rf "$LOCK"
    mkdir "$LOCK"
  else
    log "another backup is running; nothing done"
    exit 75
  fi
fi
TMP=""
cleanup() { [ -n "$TMP" ] && rm -rf "$TMP"; rm -rf "$LOCK"; }
trap cleanup EXIT
trap 'exit 130' INT TERM

# We hold the lock: any .tmp-* folder is what a crashed run left behind.
rm -rf "$ROOT"/daily/.tmp-* "$ROOT"/monthly/.tmp-*

STAMP=$(ist +%Y-%m-%d_%H%M)
FINAL="$ROOT/daily/$STAMP"
if [ -e "$FINAL" ]; then STAMP="${STAMP}_$$"; FINAL="$ROOT/daily/$STAMP"; fi
TMP="$ROOT/daily/.tmp-$STAMP-$$"
mkdir "$TMP"
log "starting $STAMP (IST) on $PGHOST"

# PostgreSQL roles without their password hashes (pg_dumpall --no-role-passwords). The staff logins of the app are
# another matter: their hashes are rows of control.client_login and ARE in the control DB dump. After a restore the
# `migrate` service gives caratflow_app its password again (APP_DB_PASSWORD), and the owner is created by the
# postgres image from POSTGRES_PASSWORD.
pg_dumpall --roles-only --no-role-passwords --file "$TMP/roles.sql"

CLIENT_DBS=$(psql -X -d "$CONTROL_DB" -At -v ON_ERROR_STOP=1 -c "SELECT db_name FROM control.client ORDER BY db_name")
for db in $CLIENT_DBS; do
  case "$db" in
    *[!a-z0-9_]*|"") log "refusing a database name outside [a-z0-9_]: '$db'"; exit 1 ;;
  esac
done

# O2: CONNECT is granted by name (PUBLIC has none) in control script 008 / client script 117. A database that lacks it
# (a client DB restored from an old backup, before `migrate` ran) is named here, instead of a bare pg_dump error.
# The names are checked above ([a-z0-9_] only), so they are safe inside the quotes.
NO_CONNECT=$(for db in "$CONTROL_DB" $CLIENT_DBS; do echo "'$db'"; done | paste -sd, -)
NO_CONNECT=$(psql -X -d "$CONTROL_DB" -At -v ON_ERROR_STOP=1 -c \
  "SELECT string_agg(datname, ' ') FROM pg_database WHERE datname IN ($NO_CONNECT) AND NOT has_database_privilege(datname, 'CONNECT')")
if [ -n "$NO_CONNECT" ]; then
  log "$PGUSER may not connect to: $NO_CONNECT. Run migrate (docker compose up -d), which grants it."
  exit 1
fi

for db in "$CONTROL_DB" $CLIENT_DBS; do
  pg_dump -Fc --file "$TMP/$db.dump" "$db"
  pg_restore --list "$TMP/$db.dump" >/dev/null # readable to the end, or the backup fails here
  log "dumped $db ($(du -k "$TMP/$db.dump" | cut -f1) kB)"
done

{
  echo "created_utc=$(date -u +%Y-%m-%dT%H:%M:%SZ)"
  echo "created_ist=$(ist +%Y-%m-%dT%H:%M)+05:30"
  echo "server=$(psql -X -d "$CONTROL_DB" -At -c 'SHOW server_version')"
  echo "pg_dump=$(pg_dump --version)"
  echo "control_db=$CONTROL_DB"
  echo "client_dbs=$(echo $CLIENT_DBS)"
  echo "not_included=PAN keys (Pan__*), JWT_SIGNING_KEY, passwords: keep .env elsewhere"
} > "$TMP/MANIFEST"
(cd "$TMP" && sha256sum roles.sql ./*.dump MANIFEST > SHA256SUMS)
date -u +%s > "$TMP/COMPLETED" # epoch of completion, read by healthcheck.sh
sync

mv "$TMP" "$FINAL" # the commit point: same file system, so the rename is atomic
TMP=""
log "complete: daily/$STAMP"

# The month's first good backup also becomes its monthly one.
MONTH=$(echo "$STAMP" | cut -c1-7)
if [ ! -e "$ROOT/monthly/$MONTH" ]; then
  TMP="$ROOT/monthly/.tmp-$MONTH-$$"
  cp -al "$FINAL" "$TMP" 2>/dev/null || cp -a "$FINAL" "$TMP" # hard links when the file system allows them
  mv "$TMP" "$ROOT/monthly/$MONTH"
  TMP=""
  log "monthly: monthly/$MONTH"
fi

# Retention: newest first by name (the names are dates), only whole backups (no leading dot).
prune() { # $1 = folder, $2 = how many to keep
  count=0
  for dir in $(ls -1 "$1" | grep -v '^\.' | sort -r); do
    count=$((count + 1))
    if [ "$count" -gt "$2" ]; then
      rm -rf "${1:?}/$dir"
      log "removed $(basename "$1")/$dir"
    fi
  done
}
prune "$ROOT/daily" "$KEEP_DAILY"
prune "$ROOT/monthly" "$KEEP_MONTHLY"

# O2: tell the outside monitor, last: only a run that got all the way here counts.
send_ping "${BACKUP_PING_URL_FILE:-/run/secrets/backup_ping_url}" "local backup"

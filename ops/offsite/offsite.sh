#!/bin/sh
# Off-site copy (O2): the `offsite` compose service (official restic image). It reads the local backups READ-ONLY and
# keeps an encrypted copy in an S3 bucket (AWS S3 Mumbai by default; any S3-compatible target, see
# docs/ops/offsite-options.md). restic encrypts on this server before upload: the provider never sees the data.
#
#   offsite.sh [schedule]         default: every OFFSITE_POLL_SECONDS (300) look for a new COMPLETE local backup
#                                 (daily/<stamp>/COMPLETED) and upload it; then forget (retention), weekly prune,
#                                 monthly check. A failed upload is tried again after OFFSITE_RETRY_SECONDS (1800).
#   offsite.sh now                upload the newest complete local backup now, then exit (0 = uploaded)
#   offsite.sh check [n/m]        restic check, reading back part n of m of the data (default: this month's 1/12)
#   offsite.sh restore [snapshot] restore a snapshot (default latest) into /restore/daily/<stamp> (mount it with -v)
#   offsite.sh restic <args>      any restic command with this service's settings (snapshots, unlock, stats, ...)
#
# Settings (.env, see .env.example): OFFSITE_REPOSITORY (s3:https://s3.ap-south-1.amazonaws.com/<bucket>/caratflow),
# OFFSITE_REGION, OFFSITE_KEEP_DAILY / MONTHLY / YEARLY; secrets OFFSITE_RESTIC_PASSWORD, OFFSITE_ACCESS_KEY_ID,
# OFFSITE_SECRET_ACCESS_KEY, OFFSITE_PING_URL arrive as compose secret files (/run/secrets), never as environment
# variables `docker inspect` shows. The S3 key goes into a credentials file in this container's tmpfs.
# OFFSITE_DISABLED=yes = deliberately off (healthy); OFFSITE_REPOSITORY empty without it = forgotten (unhealthy).
#
# The bucket keeps every object version under Object Lock, and the key may not delete versions (docs/ops/offsite-options.md):
# restic's own deletes (lock files, forget, prune) only add delete markers, so a stolen key can hide data, not destroy it.
set -u

STATE=${OFFSITE_STATE:-/state}
ROOT=${BACKUP_ROOT:-/backups}
SECRETS=${OFFSITE_SECRETS:-/run/secrets}
POLL=${OFFSITE_POLL_SECONDS:-300}
RETRY=${OFFSITE_RETRY_SECONDS:-1800}
MAX_AGE=$(( ${OFFSITE_MAX_AGE_HOURS:-26} * 3600 ))
HOST=caratflow # fixed: a container's host name changes with every start, restic groups snapshots by it

log() { echo "$(date -u '+%Y-%m-%dT%H:%M:%SZ') offsite: $*"; }
now() { date -u +%s; }
state() { cat "$STATE/$1" 2>/dev/null || echo "${2:-}"; }
put() { printf '%s\n' "$2" > "$STATE/$1"; }

mkdir -p "$STATE"
PING_LIB=${PING_LIB:-/ops-lib/ping.sh}
if [ -f "$PING_LIB" ]; then . "$PING_LIB"; else send_ping() { :; }; fi

MODE=${1:-schedule}
[ $# -gt 0 ] && shift

# ------------------------------------------------------------------------------------------------ off, or not set up
off_forever() { # $1 = message; the daily line keeps it visible in the log
  while :; do log "$1"; sleep 86400; done
}
if [ "${OFFSITE_DISABLED:-}" = "yes" ]; then
  msg="off-site is OFF (OFFSITE_DISABLED=yes): backups stay on this server only, a lost disk loses them too"
  [ "$MODE" = "schedule" ] && off_forever "$msg"
  log "$msg"; exit 1
fi
if [ -z "${OFFSITE_REPOSITORY:-}" ]; then
  msg="off-site is OFF: OFFSITE_REPOSITORY is not set in .env. Set it up (docs/ops/offsite-options.md) or set OFFSITE_DISABLED=yes"
  [ "$MODE" = "schedule" ] && off_forever "$msg"
  log "$msg"; exit 1
fi
if [ ! -s "$SECRETS/offsite_restic_password" ]; then
  msg="off-site is NOT WORKING: OFFSITE_RESTIC_PASSWORD is empty in .env"
  [ "$MODE" = "schedule" ] && off_forever "$msg"
  log "$msg"; exit 1
fi

export RESTIC_REPOSITORY="$OFFSITE_REPOSITORY"
export RESTIC_PASSWORD_FILE="$SECRETS/offsite_restic_password"
export RESTIC_CACHE_DIR="$STATE/cache"
[ -n "${OFFSITE_REGION:-}" ] && export AWS_DEFAULT_REGION="$OFFSITE_REGION"

# The S3 key: from the two secret files into a credentials file restic reads (AWS_SHARED_CREDENTIALS_FILE), in tmpfs.
if [ -s "$SECRETS/offsite_access_key_id" ] && [ -s "$SECRETS/offsite_secret_access_key" ]; then
  CRED_DIR=${OFFSITE_TMPFS:-/run/offsite}
  mkdir -p "$CRED_DIR"
  (umask 077 && {
    echo "[default]"
    echo "aws_access_key_id = $(head -n 1 "$SECRETS/offsite_access_key_id" | tr -d '\r\n')"
    echo "aws_secret_access_key = $(head -n 1 "$SECRETS/offsite_secret_access_key" | tr -d '\r\n')"
  } > "$CRED_DIR/credentials")
  export AWS_SHARED_CREDENTIALS_FILE="$CRED_DIR/credentials"
else
  log "warning: OFFSITE_ACCESS_KEY_ID / OFFSITE_SECRET_ACCESS_KEY are empty in .env"
fi

# ------------------------------------------------------------------------------------------------ restic helpers
# The repository exists and the password opens it; a missing one is created (restic init) once.
# restic's exit codes (0.17+): 10 = repository does not exist, 11 = could not lock it, 12 = wrong password.
# --no-lock: this only reads the config file. With a lock, a leftover EXCLUSIVE lock (a killed check or prune) would
# fail it with exit 11, and the unlock_stale that follows it would never run (found in the drill).
ensure_repo() {
  restic cat config --no-lock >/dev/null 2>"$STATE/last_error"
  rc=$?
  case $rc in
    0) return 0 ;;
    10)
      log "no repository yet: creating it (restic init)"
      if restic init >/dev/null 2>"$STATE/last_error"; then log "repository created"; return 0; fi
      log "restic init FAILED: $(tail -n 3 "$STATE/last_error" | tr '\n' ' ')"; return 1 ;;
    11) log "repository is LOCKED (exit 11): $LOCKED_HELP"; return 1 ;;
    12) log "WRONG restic password (OFFSITE_RESTIC_PASSWORD) for this repository: nothing uploaded"; return 1 ;;
    *) log "repository not reachable or refused (exit $rc): $(tail -n 3 "$STATE/last_error" | tr '\n' ' ')"; return 1 ;;
  esac
}

# Locks. Every restic run writes a lock file and deletes it at the end; a run killed halfway (kill -9, OOM, a container
# or server that dies) leaves it behind, and restic does NOT skip it by itself: a leftover lock of a backup blocks
# forget, prune and check (they need an exclusive lock), a leftover lock of a check or prune blocks everything
# (exit 11, "unable to create lock"). `restic unlock` (never --remove-all: that would also break a run that is busy
# right now) removes only STALE locks:
#   - one made in THIS container whose process is gone: at once;
#   - one made anywhere else (another container, e.g. the service after a restart, or `docker compose run`): only once
#     it is 30 min old (restic refreshes a live lock every 5 min). Until then the service keeps trying every POLL.
# So it runs before every upload, check, prune and restore.
LOCKED_HELP="another restic run holds the repository, or a killed run left its lock; a lock from another container counts as stale only when 30 min old"
unlock_stale() {
  out=$(restic unlock 2>&1)
  rc=$?
  if [ "$rc" -ne 0 ]; then log "restic unlock failed (exit $rc): $(echo "$out" | tail -n 2 | tr '\n' ' ')"; return 0; fi
  [ -n "$out" ] && log "stale lock(s) of a killed run: $out"
  return 0
}

# A failed forget/prune/check is tried again after $1 seconds by the schedule loop, not only after the next upload.
maint_retry() { touch "$STATE/maintenance_pending"; put next_maint $(( $(now) + $1 )); }

# Newest complete local backup: daily/<stamp> with a COMPLETED file (names are dates; '*' skips .tmp-*).
newest_complete() {
  ls -1 "$ROOT/daily" 2>/dev/null | grep -v '^\.' | sort -r | while read -r d; do
    if [ -f "$ROOT/daily/$d/COMPLETED" ]; then echo "$d"; break; fi
  done
}

# Upload one local backup folder. Its snapshot time is the backup's own time (MANIFEST), so retention counts real days.
upload() {
  stamp=$1
  dir="$ROOT/daily/$stamp"
  (cd "$dir" && sha256sum -c -s SHA256SUMS) || { log "daily/$stamp: checksums do not match, NOT uploaded"; return 1; }
  created=$(sed -n 's/^created_utc=//p' "$dir/MANIFEST" | sed 's/T/ /; s/Z$//')
  completed=$(cat "$dir/COMPLETED")
  ensure_repo || return 1
  unlock_stale
  start=$(now)
  log "uploading daily/$stamp"
  restic backup -v --host "$HOST" --tag caratflow --tag "$stamp" --time "$created" "$dir" >"$STATE/last_backup" 2>"$STATE/last_error"
  rc=$?
  # 0 = complete. 3 = a snapshot WITHOUT some files: not a good copy. 11 = locked. Anything else = no snapshot.
  if [ "$rc" -eq 11 ]; then
    log "upload of daily/$stamp NOT started: repository is LOCKED (exit 11): $LOCKED_HELP"
    return 11
  fi
  if [ "$rc" -ne 0 ]; then
    log "upload of daily/$stamp FAILED (exit $rc): $(tail -n 3 "$STATE/last_error" | tr '\n' ' ')"
    return 1
  fi
  grep -E "^Added to the repository|^processed|^snapshot .* saved" "$STATE/last_backup" | while read -r line; do log "  $line"; done
  put last_uploaded "$stamp"
  put last_uploaded_completed "$completed"
  log "uploaded daily/$stamp in $(( $(now) - start )) s"
  return 0
}

# Retention (OFFSITE_KEEP_*): forget only marks snapshots; prune (weekly) removes unused data. In a bucket with Object
# Lock both only add delete markers: the old versions stay until the lifecycle rule removes them (90 days).
forget() {
  restic forget --host "$HOST" --tag caratflow --group-by host \
    --keep-daily "${OFFSITE_KEEP_DAILY:-14}" --keep-monthly "${OFFSITE_KEEP_MONTHLY:-12}" --keep-yearly "${OFFSITE_KEEP_YEARLY:-8}" \
    >/dev/null 2>"$STATE/last_error"
  rc=$?
  case $rc in
    0) ;;
    11) log "forget not done: repository is LOCKED (exit 11): $LOCKED_HELP. Trying again in $POLL s"; maint_retry "$POLL" ;;
    *) log "forget FAILED (exit $rc, tried again in $((RETRY / 60)) min): $(tail -n 2 "$STATE/last_error" | tr '\n' ' ')"; maint_retry "$RETRY" ;;
  esac
}

prune_weekly() {
  last=$(state last_prune 0)
  [ $(( $(now) - last )) -ge 604800 ] || return 0
  unlock_stale
  log "weekly prune"
  restic prune >/dev/null 2>"$STATE/last_error"
  rc=$?
  case $rc in
    0) put last_prune "$(now)"; log "prune done" ;;
    11) log "prune not done: repository is LOCKED (exit 11): $LOCKED_HELP. Trying again in $POLL s"; maint_retry "$POLL" ;;
    *) log "prune FAILED (exit $rc, tried again in $((RETRY / 60)) min): $(tail -n 2 "$STATE/last_error" | tr '\n' ' ')"; maint_retry "$RETRY" ;;
  esac
}

# Monthly: check the repository's structure and READ BACK one twelfth of the data (month n reads part n/12: all of it
# once a year). A failed check stops the off-site ping until a check passes, so the outside monitor alerts.
# Only restic's verdict "errors found" (exit 1) means damage. A check that could not run (locked: exit 11) or was cut
# off (killed, network) says nothing about the copy: check_pending, tried again soon; the ping waits for a real check.
check() { # $1 = subset n/m
  unlock_stale
  log "restic check, reading back data part $1"
  restic check --read-data-subset="$1" >"$STATE/last_check" 2>&1
  rc=$?
  case $rc in
    0)
      rm -f "$STATE/check_failed" "$STATE/check_pending"; put last_check_month "$(date -u +%Y-%m)"; log "check passed"; return 0 ;;
    1)
      rm -f "$STATE/check_pending"; touch "$STATE/check_failed"
      log "CHECK FAILED: the off-site copy may be damaged. $(tail -n 3 "$STATE/last_check" | tr '\n' ' ') Off-site pings stop until a check passes."
      return 1 ;;
    11)
      touch "$STATE/check_pending"; maint_retry "$POLL"
      log "check could not run: repository is LOCKED (exit 11): $LOCKED_HELP. Trying again in $POLL s; no off-site ping until a check has run"
      return 11 ;;
    *)
      touch "$STATE/check_pending"; maint_retry "$RETRY"
      log "check did not complete (exit $rc: interrupted, not a verdict on the copy): $(tail -n 2 "$STATE/last_check" | tr '\n' ' ') Trying again in $((RETRY / 60)) min; no off-site ping until a check has run"
      return "$rc" ;;
  esac
}
check_monthly() {
  [ "$(state last_check_month)" = "$(date -u +%Y-%m)" ] && [ ! -f "$STATE/check_failed" ] && [ ! -f "$STATE/check_pending" ] && return 0
  check "$(date -u +%m | sed 's/^0//')/12"
}

# The off-site ping: only for a FRESH copy (the uploaded backup is under OFFSITE_MAX_AGE_HOURS, 26, old) and while the
# last check passed. A service that keeps uploading or checking an old backup must not look fine to the monitor.
ping_if_fresh() {
  age=$(( $(now) - $(state last_uploaded_completed 0) ))
  if [ -f "$STATE/check_failed" ]; then log "no off-site ping: the last check failed"; return 0; fi
  if [ -f "$STATE/check_pending" ]; then log "no off-site ping: the due check has not run yet"; return 0; fi
  if [ "$age" -ge "$MAX_AGE" ]; then log "no off-site ping: the newest uploaded backup is $((age / 3600)) h old"; return 0; fi
  send_ping "$SECRETS/offsite_ping_url" "off-site"
}

after_upload() { rm -f "$STATE/maintenance_pending"; unlock_stale; forget; prune_weekly; check_monthly; ping_if_fresh; }

# ------------------------------------------------------------------------------------------------ modes
case "$MODE" in
  schedule) ;;
  now)
    stamp=$(newest_complete)
    [ -n "$stamp" ] || { log "no complete local backup to upload"; exit 1; }
    upload "$stamp" || exit $?
    after_upload
    exit 0 ;;
  check)
    ensure_repo || exit 1
    check "${1:-$(date -u +%m | sed 's/^0//')/12}"; exit $? ;;
  restore)
    snap=${1:-latest}
    [ -d /restore ] || { log "mount the target folder: docker compose run --rm --no-deps -v ./backups:/restore offsite restore"; exit 2; }
    ensure_repo || exit 1
    unlock_stale
    mkdir -p /restore/daily
    log "restoring snapshot $snap into /restore/daily"
    # <snapshot>:<folder> restores the folder's CONTENTS: /restore/daily/<stamp>/...; --verify reads every file back.
    restic restore "$snap:/backups/daily" --host "$HOST" --tag caratflow --target /restore/daily --verify || exit 1
    stamp=$(ls -1t /restore/daily | grep -v '^\.' | head -n 1)
    (cd "/restore/daily/$stamp" && sha256sum -c -s SHA256SUMS) || { log "restored daily/$stamp: checksums do NOT match"; exit 1; }
    log "restored daily/$stamp (checksums match). Next: restore.sh /backups/daily/$stamp (docs/ops/offsite-restore.md)"
    exit 0 ;;
  restic) exec restic "$@" ;;
  *) echo "usage: offsite.sh [schedule|now|check [n/m]|restore [snapshot]|restic <args>]" >&2; exit 2 ;;
esac

log "off-site is ON: $(echo "$OFFSITE_REPOSITORY" | sed 's#//[^/@]*@#//#'), checking for new local backups every $POLL s"
ensure_repo || log "will try again at the next new backup"
while :; do
  stamp=$(newest_complete)
  if [ -n "$stamp" ] && [ "$stamp" != "$(state last_uploaded)" ] && [ "$(now)" -ge "$(state next_try 0)" ]; then
    upload "$stamp"
    rc=$?
    if [ "$rc" -eq 0 ]; then
      rm -f "$STATE/next_try"
      after_upload
    elif [ "$rc" -eq 11 ]; then
      put next_try $(( $(now) + POLL )) # locked: soon again, until the leftover lock is stale
    else
      put next_try $(( $(now) + RETRY ))
      log "next try in $((RETRY / 60)) min"
    fi
  elif [ -f "$STATE/maintenance_pending" ] && [ "$(now)" -ge "$(state next_maint 0)" ]; then
    log "trying the off-site maintenance again (forget, prune, check)"
    ensure_repo && after_upload
  fi
  sleep "$POLL"
done

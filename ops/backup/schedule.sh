#!/bin/sh
# Entry point of the `backup` service.
#   schedule (default): a backup every night at BACKUP_AT_IST (HH:MM, Indian time, default 02:30), plus one at
#                       start when the newest complete backup is too old (a new server, or one that was down).
#   now:                one backup now, then exit (docker compose run --rm backup now).
# A failed nightly run is tried again after an hour, at most 3 times; the healthcheck says when none succeeded.
set -u
DIR=$(dirname "$0")
AT=${BACKUP_AT_IST:-02:30}

log() { echo "$(date -u '+%Y-%m-%dT%H:%M:%SZ') schedule: $*"; }

run() {
  try=1
  while :; do
    sh "$DIR/backup.sh"
    rc=$?
    [ "$rc" -eq 0 ] || [ "$rc" -eq 75 ] && return 0
    [ "$try" -ge 3 ] && { log "backup failed $try times (exit $rc); next try at the next scheduled time"; return 1; }
    log "backup failed (exit $rc); trying again in 1 hour"
    try=$((try + 1))
    sleep 3600
  done
}

case "${1:-schedule}" in
  now) exec sh "$DIR/backup.sh" ;;
  schedule) ;;
  *) echo "usage: schedule.sh [schedule|now]" >&2; exit 2 ;;
esac

case "$AT" in
  [0-2][0-9]:[0-5][0-9]) ;;
  *) log "BACKUP_AT_IST must be HH:MM, got '$AT'"; exit 2 ;;
esac
# Leading zeros dropped first: in shell arithmetic "08" would be a bad octal number.
hour=$(echo "$AT" | cut -d: -f1 | sed 's/^0\(.\)/\1/')
minute=$(echo "$AT" | cut -d: -f2 | sed 's/^0\(.\)/\1/')
[ "$hour" -le 23 ] || { log "BACKUP_AT_IST hour must be 00-23, got $AT"; exit 2; }
target=$(( (hour * 60 + minute) * 60 ))

if ! sh "$DIR/healthcheck.sh" >/dev/null; then
  log "no recent complete backup: one now"
  run
fi

while :; do
  # Seconds until the next AT on the Indian clock (UTC+05:30, no daylight saving).
  now_ist=$(( $(date -u +%s) + 19800 ))
  wait=$(( (target - now_ist % 86400 + 86400) % 86400 ))
  [ "$wait" -eq 0 ] && wait=86400
  log "next backup in $((wait / 60)) min ($AT IST)"
  sleep "$wait"
  run
done

#!/bin/sh
# Dead man's switch (O2), sourced by ops/backup/backup.sh and ops/offsite/offsite.sh:
#   send_ping <file with the URL> <what, for the log>
# One plain GET to a monitor's URL (healthchecks.io, Uptime Kuma push, Better Stack heartbeat, ...) after a GOOD backup.
# The monitor alerts a person when the pings STOP, whatever the reason: a failed backup, a dead container, a dead server.
#
# Never fails or delays a backup: at most 15 s (busybox `timeout`), exit status ignored, and it runs only after the
# backup is complete. It sends no data: no body, no query string, a generic User-Agent; the URL is the monitor's own.
# The URL is logged nowhere (wget's errors would name the host: they go to /dev/null). It comes from a compose secret
# file, not an environment variable, so `docker inspect` doesn't show it. It IS briefly an argument of wget (busybox
# wget can't read it from a file and neither image has curl), so `ps` on the host shows it for those seconds. Someone
# who reads it can only send fake "OK" pings, never read anything.
# An empty .env value gives no secret file at all: then nothing is sent, and the log says pings are off.
send_ping() {
  _file=$1
  _what=$2
  if [ ! -s "$_file" ]; then
    echo "$(date -u '+%Y-%m-%dT%H:%M:%SZ') ping: no ping URL for $_what in .env: nobody is told if this stops"
    return 0
  fi
  _url=$(head -n 1 "$_file" | tr -d '\r\n')
  case "$_url" in
    https://*|http://*) ;;
    *) echo "$(date -u '+%Y-%m-%dT%H:%M:%SZ') ping: the ping URL for $_what must start with https://; nothing sent"; return 0 ;;
  esac
  if timeout 15 wget -q -T 10 -O /dev/null -U "backup-ping" "$_url" >/dev/null 2>&1; then
    echo "$(date -u '+%Y-%m-%dT%H:%M:%SZ') ping: $_what ping sent"
  else
    echo "$(date -u '+%Y-%m-%dT%H:%M:%SZ') ping: $_what ping FAILED (exit $?); the backup itself is fine"
  fi
  return 0
}

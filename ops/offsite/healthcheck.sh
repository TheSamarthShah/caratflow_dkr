#!/bin/sh
# The `offsite` service's health (O2).
#   OFFSITE_DISABLED=yes                 healthy: deliberately off (a test server); the log says "off-site is OFF" daily
#   OFFSITE_REPOSITORY empty             UNHEALTHY: a forgotten setup
#   last monthly check failed            UNHEALTHY
#   newest uploaded backup too old/none  UNHEALTHY (older than OFFSITE_MAX_AGE_HOURS, 26)
# Docker's "unhealthy" is seen by nobody: the outside monitor (OFFSITE_PING_URL) is what reaches a person.
STATE=${OFFSITE_STATE:-/state}
MAX_AGE=$(( ${OFFSITE_MAX_AGE_HOURS:-26} * 3600 ))

if [ "${OFFSITE_DISABLED:-}" = "yes" ]; then echo "off-site is OFF (OFFSITE_DISABLED=yes)"; exit 0; fi
if [ -z "${OFFSITE_REPOSITORY:-}" ]; then echo "off-site is OFF: OFFSITE_REPOSITORY is not set in .env"; exit 1; fi
if [ -f "$STATE/check_failed" ]; then echo "the last restic check FAILED: docker compose logs offsite"; exit 1; fi

completed=$(cat "$STATE/last_uploaded_completed" 2>/dev/null || echo 0)
if [ "$completed" -eq 0 ] 2>/dev/null; then echo "no backup uploaded yet"; exit 1; fi
age=$(( $(date -u +%s) - completed ))
if [ "$age" -gt "$MAX_AGE" ]; then
  echo "newest uploaded backup ($(cat "$STATE/last_uploaded" 2>/dev/null)) is $((age / 3600)) h old"
  exit 1
fi
echo "newest uploaded backup ($(cat "$STATE/last_uploaded" 2>/dev/null)) is $((age / 60)) min old"

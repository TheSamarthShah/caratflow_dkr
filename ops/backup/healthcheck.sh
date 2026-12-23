#!/bin/sh
# The `backup` service's health: healthy while the newest COMPLETE backup is at most BACKUP_MAX_AGE_HOURS (26) old.
# 26 = one nightly run plus two hours of slack, so one missed night turns the service unhealthy the next morning.
ROOT=${BACKUP_ROOT:-/backups}
MAX_AGE=$(( ${BACKUP_MAX_AGE_HOURS:-26} * 3600 ))

newest=0
for f in "$ROOT"/daily/*/COMPLETED; do # the glob skips .tmp-* (a leading dot is not matched by *)
  [ -f "$f" ] || continue
  t=$(cat "$f" 2>/dev/null || echo 0)
  [ "$t" -gt "$newest" ] 2>/dev/null && newest=$t
done

if [ "$newest" -eq 0 ]; then
  echo "no complete backup yet"
  exit 1
fi
age=$(( $(date -u +%s) - newest ))
if [ "$age" -gt "$MAX_AGE" ]; then
  echo "newest complete backup is $((age / 3600)) h old"
  exit 1
fi
echo "newest complete backup is $((age / 60)) min old"

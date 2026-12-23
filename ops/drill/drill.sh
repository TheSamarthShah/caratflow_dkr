#!/usr/bin/env bash
# O2 drill: backup login, local backup, off-site copy and a full restore from the off-site copy alone, on throwaway
# containers. Never against a real shop, a real cloud account or real keys. Needs docker (compose v2.23+), git, node 18+,
# openssl and the .NET SDK (for pan-check.cs). Runs on Linux, macOS or Git Bash on Windows.
#
#   ops/drill/drill.sh <empty work dir> <phase>...
#   phases, in this order: setup seed local offsite locks attacks ping fresh-restore teardown   (or: all)
#   (locks takes about 65 min: its cases C and D wait for restic's 30-minute stale-lock limit; they are also phases
#   locks-c and locks-d of their own, to go on from there on the same stack)
#
# Under `set -euo pipefail` a grep with no match ends the script: greps that only show log lines end in `|| true`.
# A test never pipes into `grep -q`: grep stops at the first match, the writer can then fail (SIGPIPE) and pipefail
# turns a found match into "not found". Output is kept first (has_text, a file), then searched.
# All compose calls go through COMPOSE_FILE, as the runbooks say (export COMPOSE_FILE=docker-compose.prod.yml), plus
# the drill's override: so they are the runbooks' plain `docker compose ...` commands.
#
# Everything it creates has "cfo2drill" in its name: compose projects cfo2drill (the shop), cfo2drill-s3 (the S3
# server), cfo2drill-restore (the new server), their volumes and networks, image cfo2drill/caratflow:api-drill.
# Loopback ports 18080 (API), 18333 (S3), 18090 (ping receiver). The work dir holds the drill's .env (random,
# throwaway secrets), the copies of the code and the local backups. `teardown` removes the containers, volumes,
# networks and the image; the work dir is left for you to look at.
set -euo pipefail
export MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL='*' # Git Bash: don't rewrite /data or /backups into Windows paths

W=${1:?usage: drill.sh <work dir> <phase>...}
shift
[ $# -gt 0 ] || { echo "usage: drill.sh <work dir> <phase>..."; exit 2; }
REPO=$(cd "$(dirname "$0")/../.." && (pwd -W 2>/dev/null || pwd))
mkdir -p "$W"
W=$(cd "$W" && pwd -W 2>/dev/null || pwd) # Windows: C:/... so docker can mount it
P=cfo2drill
S1="$W/server1"           # the shop's server: a copy of the working tree
S2="$W/server2"           # the NEW server: a fresh git clone + only the .env
AWSCLI=amazon/aws-cli@sha256:fb403a66a6ff9d8b166a20c18e6904b04aa25fcf8f27ce748752dcffece394f7
RESULTS="$W/results.txt"

say() { echo "== $(date -u '+%H:%M:%S') $*" | tee -a "$RESULTS"; }
result() { echo "   $*" | tee -a "$RESULTS"; }
b64() { openssl rand -base64 "$1" | tr -d '\r\n'; }
rnd() { openssl rand -base64 "$1" | tr -d '\r\n=' | tr '+/' 'xy'; }
envval() { grep "^$1=" "$W/.env" | head -n 1 | cut -d= -f2-; }
DC="env COMPOSE_PROJECT_NAME=$P COMPOSE_PATH_SEPARATOR=: COMPOSE_FILE=docker-compose.prod.yml:ops/drill/app.override.yml docker compose"
app() { (cd "$S1" && $DC "$@"); }
s3() { DRILL_WORK="$W" DRILL_S3_PORT=18333 docker compose -f "$REPO/ops/drill/s3.compose.yml" "$@"; }
aws_as() { # aws_as admin|writer|reader <aws args>: the aws cli on the S3 server's network
  local who=$1; shift
  docker run --rm -i --network cfo2drill-s3_default \
    -e AWS_ACCESS_KEY_ID="$(cat "$W/s3-$who.id")" -e AWS_SECRET_ACCESS_KEY="$(cat "$W/s3-$who.secret")" -e AWS_DEFAULT_REGION=ap-south-1 \
    $AWSCLI --endpoint-url http://s3:8333 "$@"
}
psql_owner() { docker exec -i ${P}_db psql -X -U "$(envval POSTGRES_USER)" -v ON_ERROR_STOP=1 -At "$@"; }
wait_for() { # wait_for <seconds> <description> <command...>
  local limit=$1 what=$2; shift 2
  local start; start=$(date +%s)
  until "$@" >/dev/null 2>&1; do
    [ $(( $(date +%s) - start )) -lt "$limit" ] || { say "TIMEOUT waiting for $what"; return 1; }
    sleep 2
  done
}
has_text() { # has_text <pattern> <command...>: 0 when the command's output (stdout + stderr) contains the pattern
  # Into a file, then grep the file: no pipe into grep -q (see the top), and no here-string either (<<< of a large
  # text hung on Git Bash in drill run 7, once the service log held 30 min of retries).
  local pat=$1 f; shift
  f=$(mktemp "$W/has_text.XXXXXX")
  "$@" > "$f" 2>&1 || true
  if grep -q -- "$pat" "$f"; then rm -f "$f"; return 0; fi
  rm -f "$f"; return 1
}
copy_tree() { # the working tree (tracked + new files, minus ignored ones) into $1: "a checkout" of what is being tested
  mkdir -p "$1"
  (cd "$REPO" && git ls-files -z -co --exclude-standard) | (cd "$REPO" && tar --null -T - -cf -) | tar -xf - -C "$1"
}

# ------------------------------------------------------------------------------------------------ setup
phase_setup() {
  say "setup: work dir $W"
  : > "$RESULTS"
  copy_tree "$S1"
  for who in admin writer reader; do rnd 12 > "$W/s3-$who.id"; rnd 30 > "$W/s3-$who.secret"; done
  cat > "$W/s3.json" <<EOF
{ "identities": [
  { "name": "admin",  "credentials": [{ "accessKey": "$(cat "$W/s3-admin.id")",  "secretKey": "$(cat "$W/s3-admin.secret")" }],  "actions": ["Admin", "Read", "Write", "List", "Tagging"] },
  { "name": "writer", "credentials": [{ "accessKey": "$(cat "$W/s3-writer.id")", "secretKey": "$(cat "$W/s3-writer.secret")" }], "actions": ["Read:cfdrill", "Write:cfdrill", "List:cfdrill"] },
  { "name": "reader", "credentials": [{ "accessKey": "$(cat "$W/s3-reader.id")", "secretKey": "$(cat "$W/s3-reader.secret")" }], "actions": ["Read:cfdrill", "List:cfdrill"] }
] }
EOF
  # The drill's .env: every key of .env.example, throwaway values. BACKUP_DIR relative: the same file works on server 2.
  cat > "$S1/.env" <<EOF
DOCKERHUB_USER=cfo2drill
APP_VERSION=drill
POSTGRES_USER=drillowner
POSTGRES_PASSWORD=$(rnd 24)
POSTGRES_DB=caratflow
APP_DB_PASSWORD=$(rnd 24)
UI_PORT=18081
UI_HTTPS_PORT=18443
PAN_ACTIVE_KEY_ID=1
PAN_KEY_1=$(b64 32)
PAN_HMAC_KEY=$(b64 32)
CLIENT_CODE=DRL
JWT_SIGNING_KEY=$(b64 32)
BACKUP_AT_IST=02:30
BACKUP_DIR=./backups
BACKUP_KEEP_DAILY=14
BACKUP_KEEP_MONTHLY=12
BACKUP_DB_PASSWORD=$(rnd 24)
BACKUP_PING_URL=http://host.docker.internal:18090/ping/backup-$(rnd 9)
OFFSITE_DISABLED=
OFFSITE_REPOSITORY=s3:http://host.docker.internal:18333/cfdrill/caratflow
OFFSITE_REGION=ap-south-1
OFFSITE_RESTIC_PASSWORD=$(rnd 32)
OFFSITE_ACCESS_KEY_ID=$(cat "$W/s3-writer.id")
OFFSITE_SECRET_ACCESS_KEY=$(cat "$W/s3-writer.secret")
OFFSITE_PING_URL=http://host.docker.internal:18090/ping/offsite-$(rnd 9)
OFFSITE_KEEP_DAILY=14
OFFSITE_KEEP_MONTHLY=12
OFFSITE_KEEP_YEARLY=8
INTERNAL_SUBNET=172.31.77.0/24
UI_PROXY_IP=172.31.77.10
DRILL_PREFIX=$P
DRILL_API_PORT=18080
EOF
  cp "$S1/.env" "$W/.env"

  local t; t=$(date +%s)
  s3 up -d
  wait_for 60 "the S3 server" aws_as admin s3api list-buckets
  # The bucket as docs/ops/offsite-options.md says, with a 1-day lock instead of 30 (a drill can't wait a month).
  aws_as admin s3api create-bucket --bucket cfdrill --object-lock-enabled-for-bucket >/dev/null
  aws_as admin s3api put-object-lock-configuration --bucket cfdrill \
    --object-lock-configuration '{"ObjectLockEnabled":"Enabled","Rule":{"DefaultRetention":{"Mode":"COMPLIANCE","Days":1}}}'
  result "S3 server + bucket (versioning $(aws_as admin s3api get-bucket-versioning --bucket cfdrill --query Status --output text), Object Lock COMPLIANCE 1 day): $(( $(date +%s) - t )) s"

  t=$(date +%s)
  docker build -q -t cfo2drill/caratflow:api-drill "$S1/Api" >/dev/null
  result "API image built from the copy: $(( $(date +%s) - t )) s"

  t=$(date +%s)
  app up -d db migrate api
  wait_for 180 "the API" curl -sf http://127.0.0.1:18080/api/auth/options
  result "db + migrate + api up: $(( $(date +%s) - t )) s"
  app logs migrate 2>&1 | { grep -E "Login caratflow_(app|backup)" || true; } | sed 's/^/   migrate: /' | tee -a "$RESULTS"

  app run --rm migrate client create --code DRL --name "Drill Jewellers" --owner-login drillboss --state-code 24 > "$W/client-create.txt"
  sed -n 's/.*password (shown once): //p' "$W/client-create.txt" > "$W/owner-login.pw"
  [ -s "$W/owner-login.pw" ] || { say "client create gave no password"; cat "$W/client-create.txt"; exit 1; }
  result "client DRL created"
}

# ------------------------------------------------------------------------------------------------ seed
api_env() { DRILL_API=http://127.0.0.1:18080 DRILL_CLIENT=DRL DRILL_LOGIN=drillboss DRILL_PASSWORD="$(cat "$W/owner-login.pw")" "$@"; }
phase_seed() {
  say "seed: demo masters and stock (Database/Client/Dev/DemoData.sql), then through the API: a PAN, a posted and a VOID bill"
  local db; db=$(psql_owner -d caratflow_control -c "SELECT db_name FROM control.client WHERE code = 'DRL'")
  echo "$db" > "$W/client.db"
  {
    echo "BEGIN; SELECT set_config('app.current_user_id', 'drillboss', true), set_config('app.current_branch_id', (SELECT id::text FROM core.branches WHERE is_default ORDER BY id LIMIT 1), true);"
    # What the owner enters under Masters > Branches before the first bill (a bill needs them).
    echo "UPDATE core.branches SET legal_name = 'Drill Jewellers Pvt Ltd', address = '1 Drill Bazaar', city = 'Ahmedabad', pincode = '380001', gstin = state_code || 'AAAAA0000A1Z5' WHERE is_default;"
    cat "$S1/Api/CaratFlow.Api/Database/Client/Dev/DemoData.sql"
    echo "COMMIT;"
  } | psql_owner -d "$db" -q >/dev/null
  local tags; tags=$(psql_owner -d "$db" -c "SELECT id FROM inventory.tag WHERE status = 'IN_STOCK' AND row_version = 1 AND branch_id = (SELECT id FROM core.branches WHERE is_default ORDER BY id LIMIT 1) ORDER BY id LIMIT 2" | tr '\n' ' ')
  api_env node "$S1/ops/drill/api.mjs" seed $tags > "$W/ids.json"
  result "seeded: $(cat "$W/ids.json")"
}

# ------------------------------------------------------------------------------------------------ local backup
newest_local() { ls -1 "$S1/backups/daily" 2>/dev/null | { grep -v '^\.' || true; } | sort -r | head -n 1; }
# The folder appears (atomic mv) a moment before the "complete:" log line, so wait for the line.
has_local_backup() { [ -n "$(newest_local)" ] && has_text "backup: complete: daily/" app logs backup; }
phase_local() {
  say "local: the backup service as caratflow_backup"
  local t; t=$(date +%s)
  app up -d backup
  wait_for 300 "the first local backup" has_local_backup
  result "first local backup (starts with the service): $(( $(date +%s) - t )) s, daily/$(newest_local)"
  app logs backup 2>&1 | { grep -E "dumped|complete|ping" || true; } | sed 's/^/   backup: /' | tee -a "$RESULTS"
  result "backup service user: $(docker inspect ${P}_backup --format '{{range .Config.Env}}{{println .}}{{end}}' | grep '^PGUSER=')"

  # The runbook's commands, as written there (backup-restore.md "Is it working?"): with COMPOSE_FILE, plain `docker compose`.
  result "runbook 'docker compose ps backup': $(app ps backup --format '{{.Name}} {{.Status}}' 2>&1 | tail -n 1)"
  t=$(date +%s)
  if app run --rm backup now > "$W/runbook-backup-now.log" 2>&1; then
    result "runbook 'docker compose run --rm backup now' (with its dependencies): exit 0 in $(( $(date +%s) - t )) s"
  else result "runbook 'docker compose run --rm backup now' FAILED: $(tail -n 3 "$W/runbook-backup-now.log" | tr '\n' ' ')"; exit 1; fi
  # COMPOSE_FILE=docker-compose.prod.yml alone (no drill override; `config` only, so nothing named caratflow_* starts):
  result "COMPOSE_FILE=docker-compose.prod.yml -> services: $(cd "$S1" && COMPOSE_FILE=docker-compose.prod.yml docker compose -p ${P}-cfg config --services 2>&1 | sort | tr '\n' ' ')"
  result "without COMPOSE_FILE (the developer's file) -> services: $(cd "$S1" && env -u COMPOSE_FILE docker compose -p ${P}-cfg config --services 2>&1 | sort | tr '\n' ' ')"

  # A client created AFTER the backup login: its database gets CONNECT + SELECT from client script 117.
  app run --rm migrate client create --code DRL2 --name "Drill Two" --owner-login drilltwo --state-code 27 >/dev/null
  t=$(date +%s)
  app run --rm --no-deps backup now >/dev/null 2>"$W/backup-now.err" || { cat "$W/backup-now.err"; exit 1; }
  result "backup with the later client: $(( $(date +%s) - t )) s; manifest: $(grep '^client_dbs=' "$S1/backups/daily/$(newest_local)/MANIFEST")"

  # What the backup login can't do (the xUnit BackupRoleTests cover the full list; here on the real deployment).
  local bp; bp=$(envval BACKUP_DB_PASSWORD)
  for sql in "SELECT rolpassword FROM pg_authid LIMIT 1" "DELETE FROM control.refresh_session" "CREATE TABLE public.x (i int)" "DROP DATABASE caratflow_control"; do
    result "as caratflow_backup: $sql -> $(docker exec -e PGPASSWORD="$bp" ${P}_db psql -X -h 127.0.0.1 -U caratflow_backup -d caratflow_control -Atc "$sql" 2>&1 | head -n 1)"
  done

  # No secret in `docker inspect` of any drill container. The output is saved first, then searched (no pipe into
  # grep -q, see the top). An empty secret would match nothing and prove nothing: an error. And once, a planted
  # secret in a probe container must be found, or the check itself is broken.
  inspect_has() { docker inspect "$1" > "$W/inspect.json" || { say "docker inspect $1 failed"; exit 1; }; grep -qF -- "$2" "$W/inspect.json"; }
  local planted; planted="planted-$(rnd 18)"
  docker run -d --name ${P}_leakprobe -e DRILL_PLANTED="$planted" postgres:18-alpine sleep 120 >/dev/null
  if inspect_has ${P}_leakprobe "$planted"; then result "leak check finds a planted secret in docker inspect: yes"
  else say "the leak check MISSED a planted secret: it can't be trusted"; docker rm -f ${P}_leakprobe >/dev/null; exit 1; fi
  docker rm -f ${P}_leakprobe >/dev/null
  local leaks=0 checked=0 c s v
  for c in $(docker ps -a --filter "name=${P}_" --format '{{.Names}}'); do
    for s in BACKUP_DB_PASSWORD OFFSITE_RESTIC_PASSWORD OFFSITE_SECRET_ACCESS_KEY OFFSITE_PING_URL BACKUP_PING_URL; do
      v=$(envval $s)
      [ -n "$v" ] || { say "$s is empty in the drill's .env: the leak check would prove nothing"; exit 1; }
      if inspect_has "$c" "$v"; then result "LEAK: $s in docker inspect $c"; leaks=$((leaks + 1)); fi
      checked=$((checked + 1))
    done
  done
  result "secrets of O2 in docker inspect: $leaks found in $checked container x secret checks (POSTGRES_PASSWORD/APP_DB_PASSWORD are still in migrate's and api's env, as before)"
}

# ------------------------------------------------------------------------------------------------ off-site
offsite_log_has() { has_text "$1" app logs offsite; }
offsite_log_since() { has_text "$2" app logs --since "$1" offsite; } # offsite_log_since <UTC time> <pattern>
utc_now() { date -u +%Y-%m-%dT%H:%M:%SZ; }
# A made-up, complete backup folder <name> of <bytes> random data, 30 h old (so its upload must not ping), made
# under .tmp- and renamed, as backup.sh does. Stop the offsite service first, or it may see the folder half made.
make_fake() {
  app run --rm --no-deps --entrypoint sh backup -c "
    set -e; d=/backups/daily/.tmp-$1; mkdir -p \$d; head -c $2 /dev/urandom > \$d/drill_big.dump
    old=\$(( \$(date +%s) - 108000 )); echo created_utc=\$(date -u -d @\$old +%Y-%m-%dT%H:%M:%SZ) > \$d/MANIFEST; echo \$old > \$d/COMPLETED
    cd \$d && sha256sum drill_big.dump MANIFEST > SHA256SUMS && mv \$d /backups/daily/$1" >/dev/null
}
# The made-up folder off the disk and out of the repository (forget needs the snapshot id: with only --tag and no
# policy it forgets nothing).
drop_fake() {
  # Docker Desktop's bind mount on Windows sometimes leaves the emptied folder behind on the first try.
  local i; for i in 1 2 3; do app run --rm --no-deps --entrypoint rm backup -rf "/backups/daily/$1" >/dev/null 2>&1 && break; sleep 2; done
  [ ! -e "$S1/backups/daily/$1" ] || { say "could not remove the fake folder daily/$1"; exit 1; }
  local ids; ids=$(app run --rm --no-deps -T offsite restic snapshots --tag "$1" --json 2>/dev/null | grep -o '"short_id":"[0-9a-f]*"' | cut -d'"' -f4 | tr '\n' ' ' || true)
  if [ -n "$ids" ]; then app run --rm --no-deps offsite restic forget --prune $ids >/dev/null 2>&1; result "fake snapshot $ids forgotten and pruned"
  else result "no snapshot of the fake folder found to forget"; fi
}
phase_offsite() {
  say "offsite: upload, repeat, wrong password, network cut, target full, refused key"
  local t; t=$(date +%s)
  app up -d offsite
  wait_for 300 "the first upload" offsite_log_has "uploaded daily/"
  result "first upload (repository created): $(( $(date +%s) - t )) s"
  app logs offsite 2>&1 | { grep -E "repository|uploaded|  Added|check|ping" || true; } | sed 's/^/   offsite: /' | tee -a "$RESULTS"

  # Repeat: a new local backup, uploaded by the running service (dedup: little is added). Only log lines from after
  # this point count: the first upload may already have been of the newest folder.
  t=$(date +%s)
  local since; since=$(utc_now)
  app run --rm --no-deps backup now >/dev/null 2>&1
  local stamp; stamp=$(newest_local)
  wait_for 300 "the second upload" offsite_log_since "$since" "uploaded daily/$stamp"
  result "repeat: backup + upload of daily/$stamp: $(( $(date +%s) - t )) s; $(app logs offsite 2>&1 | grep -A3 "uploading daily/$stamp" | grep -o 'Added to the repository.*' | head -n 1)"

  # Wrong restic password: refused, nothing written.
  t=$(date +%s)
  if OFFSITE_RESTIC_PASSWORD=not-the-right-password-123 app run --rm --no-deps offsite now > "$W/wrongpw.log" 2>&1; then
    result "WRONG PASSWORD WAS ACCEPTED"; else result "wrong password: refused in $(( $(date +%s) - t )) s: $(grep -o 'WRONG restic password[^:]*' "$W/wrongpw.log" | head -n 1)"; fi

  # Network cut during an upload: a large, made-up backup folder, 25 s disconnected once the upload has started.
  # Its name sorts after today's real ones (so it is "newest"); its time is 30 h ago, so its ping must NOT be sent.
  local fake; fake="$(newest_local | cut -c1-10)_9999"
  app stop offsite >/dev/null 2>&1 # else the running service may see the folder half made
  make_fake "$fake" 800000000
  t=$(date +%s)
  app run -d --no-deps --name ${P}_cut offsite now >/dev/null
  wait_for 120 "the big upload to start" has_text "uploading daily/$fake" docker logs ${P}_cut
  sleep 1
  docker network disconnect ${P}_offsite_network ${P}_cut
  result "network cut at +$(( $(date +%s) - t )) s, 1 s into the upload of 800 MB"
  sleep 25
  docker network connect ${P}_offsite_network ${P}_cut
  local rc; rc=$(docker wait ${P}_cut)
  result "network back after 25 s; the run ended with exit $rc after $(( $(date +%s) - t )) s: $(docker logs ${P}_cut 2>&1 | grep -E 'uploaded|FAILED|no off-site ping|Added' | tr '\n' ' ')"
  docker rm ${P}_cut >/dev/null
  drop_fake "$fake"

  # Target full: a 1 MB quota on the bucket, then the next upload.
  docker exec cfo2drill_s3 sh -c 'printf "s3.bucket.quota -name=cfdrill -op=set -sizeMB=1\ns3.bucket.quota.enforce -apply\n" | weed shell' >/dev/null 2>&1 || true
  app run --rm --no-deps backup now >/dev/null 2>&1
  t=$(date +%s)
  if app run --rm --no-deps offsite now > "$W/full.log" 2>&1; then result "TARGET FULL: upload still succeeded (quota not enforced by this S3 server)"
  else result "target full: refused in $(( $(date +%s) - t )) s: $(grep -o 'FAILED.*\|refused.*' "$W/full.log" | head -n 1 | cut -c1-200)"; fi
  docker exec cfo2drill_s3 sh -c 'printf "s3.bucket.quota -name=cfdrill -op=remove\ns3.bucket.quota.enforce -apply\n" | weed shell' >/dev/null 2>&1 || true

  # Refused: a wrong secret key.
  t=$(date +%s)
  if OFFSITE_SECRET_ACCESS_KEY=wrong-secret-key-for-the-drill app run --rm --no-deps offsite now > "$W/refused.log" 2>&1; then result "WRONG KEY ACCEPTED"
  else result "refused key: failed in $(( $(date +%s) - t )) s: $(grep -o 'not reachable.*\|FAILED.*' "$W/refused.log" | head -n 1 | cut -c1-200)"; fi

  app up -d offsite
  wait_for 300 "the upload after the failures" offsite_log_has "uploaded daily/$(newest_local)"
  result "after the failures the service uploads daily/$(newest_local) by itself"
  app run --rm --no-deps offsite restic snapshots --compact 2>&1 | tail -n 4 | sed 's/^/   /' | tee -a "$RESULTS"
}

# ------------------------------------------------------------------------------------------------ killed runs, locks
# restic does not skip a lock left by a killed run. offsite.sh runs `restic unlock` (stale locks only) before each
# upload, check, prune and restore: a lock of THIS container whose process is gone goes at once, one of another
# container only once 30 min old. Each case: kill -9, then nobody helps; the service must recover by itself.
locks_now() { app run --rm --no-deps -T offsite restic list locks --no-lock 2>/dev/null | grep -c '^[0-9a-f]\{64\}$' || true; }
has_lock() { [ "$(locks_now)" -ge 1 ]; }
state_has() { docker exec ${P}_offsite test -e "/state/$1"; }
since_lines() { # since_lines <UTC time> <ERE>: the service's matching log lines since then, short
  local f; f=$(mktemp "$W/since.XXXXXX")
  app logs --no-log-prefix --since "$1" offsite > "$f" 2>&1 || true
  { grep -E -- "$2" "$f" || true; } | sed 's/^[0-9TZ:-]* offsite: //' | cut -c1-150 | sed 's/^/        /'
  rm -f "$f"
}
# The made-up snapshot's tag (<date>_9999) from the repository: locks-d may run on a later day than locks.
fake_in_repo() { app run --rm --no-deps -T offsite restic snapshots --json 2>/dev/null | grep -o '"[0-9]\{4\}-[0-9-]*_9999"' | tr -d '"' | head -n 1 || true; }
wait_quick() { # wait_quick <seconds> <description> <command...>: like wait_for, polling every 0.3 s
  local limit=$1 what=$2; shift 2
  local start; start=$(date +%s)
  until "$@" >/dev/null 2>&1; do
    [ $(( $(date +%s) - start )) -lt "$limit" ] || { say "TIMEOUT waiting for $what"; return 1; }
    sleep 0.3
  done
}
phase_locks() {
  say "locks: restic runs killed with kill -9 during an upload and during a check; nobody helps afterwards"
  local t since fake stamp
  fake="$(newest_local | cut -c1-10)_9999"
  app stop offsite >/dev/null 2>&1
  make_fake "$fake" 300000000 # 300 MB: an upload and a check that last long enough to be killed halfway
  app up -d offsite >/dev/null 2>&1

  # A. The service's own upload, killed (same container: its lock is stale at once, the process is gone).
  since=$(utc_now)
  wait_quick 300 "the service's upload of daily/$fake" offsite_log_since "$since" "uploading daily/$fake"
  sleep 2
  t=$(date +%s)
  docker exec ${P}_offsite pkill -9 restic
  wait_for 600 "the upload after the kill" offsite_log_since "$since" "uploaded daily/$fake"
  result "A. kill -9 of the service's upload: uploaded by itself $(( $(date +%s) - t )) s later:"
  since_lines "$since" 'FAILED|stale lock|LOCKED|uploaded' | tee -a "$RESULTS"

  # B. A check in the service's container, killed during its read (exclusive lock, same container).
  since=$(utc_now)
  docker exec ${P}_offsite rm -f /state/last_check
  docker exec -d ${P}_offsite sh -c 'sh /offsite/offsite.sh check 1/1 > /state/drill-check.log 2>&1'
  wait_quick 300 "the check to read data" has_text 'read all data\|data packs' docker exec ${P}_offsite cat /state/last_check
  docker exec ${P}_offsite pkill -9 restic
  sleep 2
  result "B. kill -9 of a check (exclusive lock) in the service's container: $(locks_now) lock(s) left; the check said: $(docker exec ${P}_offsite cat /state/drill-check.log | grep -o 'check did not complete[^:]*\|CHECK FAILED\|check passed' | head -n 1); check_pending=$(state_has check_pending && echo yes || echo no) check_failed=$(state_has check_failed && echo yes || echo no)"
  t=$(date +%s)
  # Nobody helps: the service retries the interrupted check by itself (maintenance, after RETRY: 20 s in the drill).
  wait_for 600 "the check run again by the service" offsite_log_since "$since" "check passed"
  result "   the service ran the check again by itself $(( $(date +%s) - t )) s later (ping only after it passed):"
  since_lines "$since" 'stale lock|LOCKED|maintenance|check|ping' | tee -a "$RESULTS"
  # The made-up folder off the disk now: its name sorts after every real one, so the service would keep taking it for
  # the newest backup. Its 300 MB snapshot stays in the repository for D's check to read (drop_fake removes it later).
  local i; for i in 1 2 3; do app run --rm --no-deps --entrypoint rm backup -rf "/backups/daily/$fake" >/dev/null 2>&1 && break; sleep 2; done
  [ ! -e "$S1/backups/daily/$fake" ] || { say "could not remove the fake folder daily/$fake"; exit 1; }

  phase_locks_c
  phase_locks_d
}

# C and D are phases of their own too (locks-c, locks-d), so a run can go on from there on the same stack.
phase_locks_c() {
  local t since stamp
  # C. An upload in ANOTHER container, killed (docker kill: like a server that dies). Its lock is not exclusive:
  # uploads go on, forget/prune/check are locked out until the lock is 30 min old; no ping until the check ran.
  app run -d --no-deps --name ${P}_lockc offsite restic backup --host drill-junk --tag drill-junk \
    --stdin-from-command -- head -c 3000000000 /dev/urandom >/dev/null
  wait_for 120 "the other container's lock" has_lock
  sleep 3
  docker kill -s KILL ${P}_lockc >/dev/null; docker rm ${P}_lockc >/dev/null
  t=$(date +%s); since=$(utc_now)
  result "C. kill -9 of an upload in another container: $(locks_now) lock(s) left"
  docker exec ${P}_offsite rm -f /state/last_check_month # the monthly check is due again
  app run --rm --no-deps backup now >/dev/null 2>&1; stamp=$(newest_local)
  wait_for 300 "the upload next to the stale lock" offsite_log_since "$since" "uploaded daily/$stamp"
  wait_for 120 "the locked-out check" offsite_log_since "$since" "no off-site ping"
  result "   while the lock is younger than 30 min:"
  since_lines "$since" 'uploaded daily|LOCKED|ping|damaged' | head -n 6 | tee -a "$RESULTS"
  wait_for 2400 "the check once the lock is stale (30 min)" offsite_log_since "$since" "check passed"
  result "   recovered by itself $(( $(date +%s) - t )) s after the kill; afterwards:"
  since_lines "$since" 'stale lock|check passed|ping' | grep -v 'no off-site ping' | tail -n 4 | tee -a "$RESULTS"
  result "   in all that time: $(since_lines "$since" 'LOCKED' | wc -l) LOCKED lines, $(since_lines "$since" 'damaged|CHECK FAILED' | wc -l) 'damaged' lines, check_failed=$(state_has check_failed && echo yes || echo no)"
}

phase_locks_d() {
  local t since stamp fake
  # D. A check in ANOTHER container, killed during its read (exclusive lock): every upload is locked out (exit 11)
  # until the lock is 30 min old, then the service uploads by itself.
  app run -d --no-deps --name ${P}_lockd offsite restic check --read-data >/dev/null
  wait_quick 300 "the other container's check to read data" has_text 'read all data' docker logs ${P}_lockd
  docker kill -s KILL ${P}_lockd >/dev/null; docker rm ${P}_lockd >/dev/null
  t=$(date +%s); since=$(utc_now)
  result "D. kill -9 of a check in another container: $(locks_now) lock(s) left"
  app run --rm --no-deps backup now >/dev/null 2>&1; stamp=$(newest_local)
  wait_for 120 "the first locked-out upload" offsite_log_since "$since" "NOT started"
  since_lines "$since" 'NOT started' | head -n 1 | tee -a "$RESULTS"
  wait_for 2400 "the upload once the lock is stale (30 min)" offsite_log_since "$since" "uploaded daily/$stamp"
  result "   uploaded daily/$stamp by itself $(( $(date +%s) - t )) s after the kill, after $(since_lines "$since" 'NOT started' | wc -l) locked-out tries; 'damaged' lines: $(since_lines "$since" 'damaged|CHECK FAILED' | wc -l)"
  since_lines "$since" 'stale lock|uploaded daily' | tail -n 2 | tee -a "$RESULTS"
  result "   locks left now: $(locks_now)"

  fake=$(fake_in_repo)
  app stop offsite >/dev/null 2>&1
  if [ -n "$fake" ]; then drop_fake "$fake"; else result "no made-up snapshot left to drop"; fi
  app up -d offsite >/dev/null 2>&1
}

# ------------------------------------------------------------------------------------------------ attacks on the bucket
phase_attacks() {
  say "attacks: what the server's key (writer) can do to the off-site copy"
  local key v
  key=$(aws_as admin s3api list-objects-v2 --bucket cfdrill --prefix caratflow/data/ --query 'Contents[0].Key' --output text)
  v=$(aws_as admin s3api list-object-versions --bucket cfdrill --prefix "$key" --query 'Versions[0].VersionId' --output text)
  result "delete a version:     $(aws_as writer s3api delete-object --bucket cfdrill --key "$key" --version-id "$v" 2>&1 | tail -n 1 | cut -c1-110)"
  result "bypass governance:    $(aws_as writer s3api delete-object --bucket cfdrill --key "$key" --version-id "$v" --bypass-governance-retention 2>&1 | tail -n 1 | cut -c1-110)"
  result "shorten retention:    $(aws_as writer s3api put-object-retention --bucket cfdrill --key "$key" --version-id "$v" --retention '{"Mode":"GOVERNANCE","RetainUntilDate":"2026-01-01T00:00:00Z"}' 2>&1 | tail -n 1 | cut -c1-110)"
  result "change the lock:      $(aws_as writer s3api put-object-lock-configuration --bucket cfdrill --object-lock-configuration '{"ObjectLockEnabled":"Enabled"}' 2>&1 | tail -n 1 | cut -c1-110)"
  result "suspend versioning:   $(aws_as writer s3api put-bucket-versioning --bucket cfdrill --versioning-configuration Status=Suspended 2>&1 | tail -n 1 | cut -c1-110)"
  result "delete the bucket:    $(aws_as writer s3api delete-bucket --bucket cfdrill 2>&1 | tail -n 1 | cut -c1-110)"
  result "admin deletes a locked version: $(aws_as admin s3api delete-object --bucket cfdrill --key "$key" --version-id "$v" 2>&1 | tail -n 1 | cut -c1-110)"

  # The worst the key CAN do: hide everything (delete markers). Then the admin key (never on the server) recovers.
  local t since; t=$(date +%s); since=$(date -u +%Y-%m-%dT%H:%M:%S)
  aws_as writer s3 rm --recursive --quiet s3://cfdrill/caratflow/
  result "writer 'deleted' everything: $(aws_as admin s3api list-objects-v2 --bucket cfdrill --query 'KeyCount' --output text) objects visible; restic: $(app run --rm --no-deps offsite restic snapshots 2>&1 | tail -n 1 | cut -c1-100)"
  # docs/ops/offsite-restore.md section 3: only the markers that are the CURRENT version and were made since the attack
  # began. restic's own older markers (lock files, pruned packs) stay, or stale locks and dead packs would come back.
  # (</dev/null: aws_as runs docker with -i, which would swallow the rest of the list.)
  aws_as admin s3api list-object-versions --bucket cfdrill --prefix caratflow/ --query 'DeleteMarkers[?IsLatest].[Key,VersionId,LastModified]' --output text \
    | awk -v since="$since" '$3 >= since { print $1, $2 }' \
    | while read -r k id; do aws_as admin s3api delete-object --bucket cfdrill --key "$k" --version-id "$id" </dev/null >/dev/null; done
  result "admin removed the delete markers in $(( $(date +%s) - t )) s: $(app run --rm --no-deps offsite restic snapshots --compact 2>&1 | grep -c '^[0-9a-f]\{8\} ') snapshots back; $(app run --rm --no-deps offsite check 1/1 2>&1 | grep -o 'check passed\|CHECK FAILED')"

  # The 3-monthly check from another PC: a READ-ONLY key lists the snapshots and restores one.
  t=$(date +%s)
  local out
  out=$(docker run --rm --network cfo2drill-s3_default -e AWS_ACCESS_KEY_ID="$(cat "$W/s3-reader.id")" -e AWS_SECRET_ACCESS_KEY="$(cat "$W/s3-reader.secret")" \
    -e AWS_DEFAULT_REGION=ap-south-1 -e RESTIC_REPOSITORY=s3:http://s3:8333/cfdrill/caratflow -e RESTIC_PASSWORD="$(envval OFFSITE_RESTIC_PASSWORD)" \
    --entrypoint sh restic/restic:0.20.0@sha256:93999df80d4ac6cb148e82d2ef1fe6a81996f17ff535e772723538211b31555a -c \
    'restic snapshots --no-lock --compact | tail -n 2 | head -n 1; restic restore latest --no-lock --target /tmp/r >/dev/null && cd /tmp/r/backups/daily/* && sha256sum -c -s SHA256SUMS && echo restored-and-checksums-match' 2>&1 || true)
  result "read-only key from 'another PC' ($(( $(date +%s) - t )) s): $(echo "$out" | tr '\n' ' ')"
  result "read-only key may not write: $(aws_as reader s3api put-object --bucket cfdrill --key caratflow/x --body /etc/hostname 2>&1 | tail -n 1 | cut -c1-100)"
}

# ------------------------------------------------------------------------------------------------ pings
phase_ping() {
  say "ping: what the monitor receives, and a slow monitor"
  docker rm -f ${P}_pings >/dev/null 2>&1 || true
  # A tiny HTTP listener that logs each request (request line and headers) and answers 200.
  docker run -d --name ${P}_pings -p 127.0.0.1:18090:8080 postgres:18-alpine sh -c \
    'while true; do printf "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n" | nc -l -p 8080 | head -n 8; echo ---; done' >/dev/null
  sleep 2
  local t; t=$(date +%s)
  app run --rm --no-deps backup now > "$W/ping-backup.log" 2>&1
  result "backup with a working monitor: $(( $(date +%s) - t )) s; $(grep -o 'ping: .*' "$W/ping-backup.log" | head -n 1)"
  app restart offsite >/dev/null
  wait_for 300 "the off-site ping" has_text 'GET /ping/offsite' docker logs ${P}_pings
  result "the monitor received:"
  docker logs ${P}_pings 2>&1 | tr -d '\r' | grep -v '^$' | sed 's#/ping/\(backup\|offsite\)-[A-Za-z0-9]*#/ping/\1-<token>#' | head -n 12 | sed 's/^/     /' | tee -a "$RESULTS"
  docker rm -f ${P}_pings >/dev/null

  # A monitor that never answers (non-routable address): the backup must not wait more than the 15 s cap.
  t=$(date +%s)
  BACKUP_PING_URL=http://10.255.255.1/ping app run --rm --no-deps backup now > "$W/ping-slow.log" 2>&1
  result "backup with a dead monitor: $(( $(date +%s) - t )) s (exit 0); $(grep -o 'ping: .*' "$W/ping-slow.log" | head -n 1)"
  result "the URL in the logs: $(grep -c 'host.docker.internal\|10.255.255.1' "$W/ping-backup.log" "$W/ping-slow.log" | tr '\n' ' ')"

  # Off-site switched off on purpose vs forgotten: the healthcheck.
  local h1 h2
  h1=$(OFFSITE_DISABLED=yes app run --rm --no-deps --entrypoint sh offsite /offsite/healthcheck.sh; echo " exit $?") || true
  h2=$(OFFSITE_REPOSITORY= app run --rm --no-deps --entrypoint sh offsite /offsite/healthcheck.sh; echo " exit $?") || true
  result "healthcheck OFFSITE_DISABLED=yes: $h1 | repository unset: $h2"
  t=$(date +%s)
  if OFFSITE_DISABLED=yes app up -d --wait --wait-timeout 120 offsite >/dev/null 2>&1; then
    result "up --wait with OFFSITE_DISABLED=yes: healthy after $(( $(date +%s) - t )) s; log: $(app logs offsite 2>&1 | grep -o 'off-site is OFF.*' | tail -n 1 | cut -c1-60)"
  else result "up --wait with OFFSITE_DISABLED=yes FAILED"; fi
  app up -d offsite >/dev/null 2>&1 # back to the drill's real setting
}

# ------------------------------------------------------------------------------------------------ restore on a new server
phase_fresh_restore() {
  say "fresh-restore: the shop's server is gone. A new, empty folder: fresh git clone + a copy of .env + the off-site copy"
  local t0 t; t0=$(date +%s)
  app down -v >/dev/null 2>&1 # server 1 with its database volume, gone (its local backups folder is not used)
  git clone -q --branch "$(git -C "$REPO" rev-parse --abbrev-ref HEAD)" "$REPO" "$S2"
  cp "$W/.env" "$S2/.env"
  local C=$DC # docs/ops/offsite-restore.md: export COMPOSE_FILE=..., then plain `docker compose`
  cd "$S2"
  t=$(date +%s)
  docker build -q -t cfo2drill/caratflow:api-drill Api >/dev/null
  result "image built from the fresh clone: $(( $(date +%s) - t )) s"

  # docs/ops/offsite-restore.md, step by step.
  t=$(date +%s)
  $C run --rm --no-deps -v ./backups:/restore offsite restore > "$W/fresh-offsite-restore.log" 2>&1
  local stamp; stamp=$(ls -1 "$S2/backups/daily" | sort -r | head -n 1)
  result "1. restic restore of the latest snapshot: $(( $(date +%s) - t )) s -> daily/$stamp ($(grep -o 'checksums match' "$W/fresh-offsite-restore.log" | head -n 1))"
  t=$(date +%s)
  $C up -d --wait db >/dev/null 2>&1
  grep '^POSTGRES_PASSWORD=' .env | cut -d= -f2- | $C run --rm -T --no-deps -e PGUSER="$(envval POSTGRES_USER)" \
    --entrypoint /bin/sh backup /ops/restore.sh --owner-password-stdin "/backups/daily/$stamp" > "$W/fresh-restore.log" 2>&1
  result "2. db up + restore.sh: $(( $(date +%s) - t )) s; $(grep -o 'ended .*' "$W/fresh-restore.log" | head -n 1)"
  t=$(date +%s)
  $C up -d db migrate api backup offsite >/dev/null 2>&1
  wait_for 180 "the restored API" curl -sf http://127.0.0.1:18080/api/auth/options
  result "3. migrate + api + backup + offsite up: $(( $(date +%s) - t )) s"
  result "4. checks: $(cd "$W" && api_env node "$S2/ops/drill/api.mjs" verify "$W/ids.json")"
  local db; db=$(cat "$W/client.db")
  local row; row=$(docker exec ${P}_db psql -X -U "$(envval POSTGRES_USER)" -d "$db" -At -F ' ' -c \
    "SELECT 'DRL', encode(pan_enc, 'hex'), encode(pan_hmac, 'hex') FROM core.parties WHERE id = $(node -e "console.log(require('$W/ids.json').partyId)")")
  result "   PAN: $(echo "$row" | PAN_ACTIVE_KEY_ID=1 PAN_KEY_1="$(envval PAN_KEY_1)" PAN_HMAC_KEY="$(envval PAN_HMAC_KEY)" dotnet run "$S2/ops/drill/pan-check.cs" 2>&1 | tail -n 1)"
  result "   PAN with OTHER keys: $(echo "$row" | PAN_ACTIVE_KEY_ID=1 PAN_KEY_1="$(b64 32)" PAN_HMAC_KEY="$(b64 32)" dotnet run "$S2/ops/drill/pan-check.cs" 2>&1 | grep -o 'PAN_DECRYPT_FAILED\|Unhandled[^:]*' | head -n 1)"
  result "   sessions ended with reason: $(docker exec ${P}_db psql -X -U "$(envval POSTGRES_USER)" -d caratflow_control -At -c "SELECT string_agg(DISTINCT revoked_reason, ',') FROM control.refresh_session")"
  result "whole restore, empty folder to signed-in shop (clone, image build, restore, start, checks): $(( $(date +%s) - t0 )) s total"
  cd "$REPO"
}

# ------------------------------------------------------------------------------------------------ teardown
phase_teardown() {
  say "teardown"
  docker rm -f ${P}_pings ${P}_cut >/dev/null 2>&1 || true
  (cd "$S1" 2>/dev/null && docker compose -p $P --env-file .env -f docker-compose.prod.yml -f ops/drill/app.override.yml down -v --remove-orphans) >/dev/null 2>&1 || true
  (cd "$S2" 2>/dev/null && docker compose -p $P --env-file .env -f docker-compose.prod.yml -f ops/drill/app.override.yml down -v --remove-orphans) >/dev/null 2>&1 || true
  s3 down -v >/dev/null 2>&1 || true
  docker image rm cfo2drill/caratflow:api-drill >/dev/null 2>&1 || true
  result "left over: $(docker ps -a --filter name=cfo2drill -q | wc -l) containers, $(docker volume ls -q | grep -c cfo2drill) volumes, $(docker network ls -q --filter name=cfo2drill | wc -l) networks"
}

[ "$1" = "all" ] && set -- setup seed local offsite locks attacks ping fresh-restore teardown
for phase in "$@"; do
  case "$phase" in
    setup) phase_setup ;; seed) phase_seed ;; local) phase_local ;; offsite) phase_offsite ;; locks) phase_locks ;;
    locks-c) phase_locks_c ;; locks-d) phase_locks_d ;;
    attacks) phase_attacks ;; ping) phase_ping ;; fresh-restore) phase_fresh_restore ;; teardown) phase_teardown ;;
    *) echo "unknown phase $phase"; exit 2 ;;
  esac
done

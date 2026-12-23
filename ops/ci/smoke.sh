#!/usr/bin/env bash
# Production smoke test: builds both images, starts db + migrate + api + ui from docker-compose.prod.yml (with the
# override ops/ci/compose.ci.yml: everything named cfci2), creates a client, and checks the running setup through
# NGINX on HTTPS. Runs in CI (job "images") and on a developer machine with Docker, bash, curl, openssl and node.
#   ops/ci/smoke.sh             run the test (exit 0 = passed, 1 = a check failed, 3 = refused: a name or port is taken)
#   ops/ci/smoke.sh --cleanup   remove what an interrupted run left behind (only cfci2 containers, volume, network, images)
# Optional: CFCI2_HTTP_PORT (38180), CFCI2_HTTPS_PORT (38543), CFCI2_SUBNET (172.31.231.0/24), CFCI2_PROXY_IP (.10).
#
# It never touches anything that is not its own: before it creates anything it checks the merged compose config
# (every container, volume and network is cfci2_*), that none of those names exists yet, that its ports are free
# and that its subnet overlaps no Docker network; if one check fails it stops (exit 3) without removing anything.
# The env file (random secrets) and the certificate live in a temp folder outside the repo and are deleted at the end.
#
# Under `set -o pipefail`, `cmd | grep -q x` can fail even when x is there (grep exits at the first match, cmd gets
# SIGPIPE and the pipe reports 141). So every output is saved to a file first and searched there.
set -Eeuo pipefail

# Git Bash on Windows: do not rewrite arguments such as "/CN=localhost" into Windows paths. Paths handed to Windows
# programs (docker, node) are converted explicitly with winpath instead.
export MSYS_NO_PATHCONV=1
winpath() { if command -v cygpath >/dev/null 2>&1; then cygpath -m "$1"; else printf '%s\n' "$1"; fi; }

repo=$(winpath "$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)")
cd "$repo"

readonly PROJECT=cfci2
readonly API_IMAGE=cfci2-caratflow:api-smoke UI_IMAGE=cfci2-caratflow:ui-smoke
readonly CLIENT=SMOKE CLIENT_DB=cf_smoke OWNER_LOGIN=smoke.owner STATE_CODE=24
HTTP_PORT=${CFCI2_HTTP_PORT:-38180}
HTTPS_PORT=${CFCI2_HTTPS_PORT:-38543}
SUBNET=${CFCI2_SUBNET:-172.31.231.0/24}
PROXY_IP=${CFCI2_PROXY_IP:-${SUBNET%.*}.10}
MODE=${1:-run}
[[ "$MODE" == run || "$MODE" == --cleanup ]] || { echo "usage: smoke.sh [--cleanup]" >&2; exit 2; }

OWNED=0          # 1 once this run may have created Docker objects: only then does cleanup touch Docker
WORK="" ENVF="" OWNER_PW=""
START=$SECONDS PHASE="" PHASE_START=$SECONDS
TIMES=()

log()   { printf '[%4ss] %s\n' "$((SECONDS - START))" "$*"; }
ok()    { printf '   ok  %s\n' "$*"; }
fail()  { printf 'FAIL: %s\n' "$*" >&2; exit 1; }
phase() {
    [[ -n "$PHASE" ]] && TIMES+=("$PHASE|$((SECONDS - PHASE_START))")
    PHASE=$1 PHASE_START=$SECONDS
    log "== $PHASE"
}
trap 'echo "FAILED at line $LINENO: $BASH_COMMAND" >&2' ERR

dc() {
    docker compose -p "$PROJECT" --project-directory "$repo" --env-file "$ENVF" \
        -f "$repo/docker-compose.prod.yml" -f "$repo/ops/ci/compose.ci.yml" "$@"
}
helper() { node "$repo/ops/ci/smoke-helpers.mjs" "$@"; }

print_logs() {
    log "== logs (secrets hidden)"
    dc ps -a > "$WORK/ps.txt" 2>&1 || true
    cat "$WORK/ps.txt"
    dc logs --no-color --timestamps db migrate api ui > "$WORK/logs.raw" 2>&1 || true
    for f in "$WORK"/*.log; do [[ -f "$f" ]] && { echo "--- $(basename "$f")"; cat "$f"; } >> "$WORK/logs.raw"; done
    helper redact "$ENVF" "$OWNER_PW" < "$WORK/logs.raw" || echo "(logs could not be redacted, so they are not shown)"
}

cleanup() {
    local rc=$?
    trap '' INT TERM   # a second Ctrl+C must not stop the cleanup half-way
    trap - ERR
    set +e
    if [[ "$OWNED" == 1 ]]; then
        [[ "$rc" != 0 && "$MODE" == run ]] && print_logs
        if [[ "$MODE" == run ]]; then phase "cleanup (only cfci2)"; else log "== cleanup (only cfci2)"; fi
        dc --profile cfci2-never down --volumes --remove-orphans --timeout 10 > "$WORK/down.txt" 2>&1
        cat "$WORK/down.txt"
        # By exact name only: never a prune, never another project's objects.
        for c in cfci2_db cfci2_migrate cfci2_api cfci2_ui cfci2_backup cfci2_offsite; do
            docker container inspect "$c" > /dev/null 2>&1 && docker rm -f "$c" > /dev/null
        done
        docker volume inspect cfci2_pgdata > /dev/null 2>&1 && docker volume rm cfci2_pgdata > /dev/null
        docker network inspect cfci2_internal_network > /dev/null 2>&1 && docker network rm cfci2_internal_network > /dev/null
        for i in "$API_IMAGE" "$UI_IMAGE"; do
            docker image inspect "$i" > /dev/null 2>&1 && docker image rm "$i" > /dev/null
        done
        local left=""
        for c in cfci2_db cfci2_migrate cfci2_api cfci2_ui cfci2_backup cfci2_offsite; do
            docker container inspect "$c" > /dev/null 2>&1 && left+=" container:$c"
        done
        docker volume inspect cfci2_pgdata > /dev/null 2>&1 && left+=" volume:cfci2_pgdata"
        docker network inspect cfci2_internal_network > /dev/null 2>&1 && left+=" network:cfci2_internal_network"
        for i in "$API_IMAGE" "$UI_IMAGE"; do docker image inspect "$i" > /dev/null 2>&1 && left+=" image:$i"; done
        if [[ -n "$left" ]]; then echo "cleanup: still there:$left" >&2; [[ "$rc" == 0 ]] && rc=1; else ok "nothing of cfci2 is left"; fi
    fi
    # The temp folder holds the env file and the key: remove it, but only a folder this script made.
    [[ -n "$WORK" && "$(basename "$WORK")" == cfci2.* ]] && rm -rf "$WORK"
    if [[ "$MODE" == run ]]; then
        [[ -n "$PHASE" ]] && TIMES+=("$PHASE|$((SECONDS - PHASE_START))")
        echo
        echo "Durations:"
        local t; for t in "${TIMES[@]}"; do printf '  %-28s %5ss\n' "${t%%|*}" "${t##*|}"; done
        printf '  %-28s %5ss\n' total "$((SECONDS - START))"
        if [[ -n "${GITHUB_STEP_SUMMARY:-}" ]]; then
            { echo "### Production smoke test: $([[ $rc == 0 ]] && echo passed || echo "FAILED (exit $rc)")"
              echo '| Phase | Seconds |'; echo '|---|---:|'
              for t in "${TIMES[@]}"; do echo "| ${t%%|*} | ${t##*|} |"; done
              echo "| total | $((SECONDS - START)) |"; } >> "$GITHUB_STEP_SUMMARY"
        fi
        [[ "$rc" == 0 ]] && echo "SMOKE TEST PASSED" || echo "SMOKE TEST FAILED (exit $rc)" >&2
    fi
    exit "$rc"
}
trap cleanup EXIT
trap 'echo "interrupted" >&2; exit 130' INT TERM

# ---------------------------------------------------------------------------------------------------------------
phase "preflight"
for tool in docker curl openssl node; do command -v "$tool" > /dev/null || fail "$tool is not installed"; done
docker info > /dev/null 2>&1 || fail "Docker is not running"
ver=$(docker compose version --short) || fail "docker compose v2 is not available"
ver=${ver#v}; IFS=. read -r vmaj vmin _ <<< "$ver"
(( vmaj > 2 || (vmaj == 2 && vmin >= 24) )) || fail "docker compose $ver is too old: ops/ci/compose.ci.yml needs 2.24+ (!override)"

# The temp folder: outside the repository (RUNNER_TEMP in GitHub Actions).
base=$(winpath "${RUNNER_TEMP:-${TMPDIR:-/tmp}}")
WORK=$(winpath "$(mktemp -d "$base/cfci2.XXXXXX")")
case "$WORK/" in "$repo"/*) fail "the temp folder $WORK is inside the repository" ;; esac
chmod 700 "$WORK"
ENVF="$WORK/smoke.env"
CERT_DIR="$WORK/certs"

CFCI2_HTTP_PORT=$HTTP_PORT CFCI2_HTTPS_PORT=$HTTPS_PORT CFCI2_SUBNET=$SUBNET CFCI2_PROXY_IP=$PROXY_IP \
    CFCI2_CLIENT_CODE=$CLIENT bash "$repo/ops/ci/make-env.sh" "$repo/.env.example" "$ENVF"
echo "CFCI2_CERT_DIR=$CERT_DIR" >> "$ENVF"
# A variable in the shell wins over the env file when compose fills in ${...}: drop every name the file sets.
while IFS='=' read -r name _; do [[ -n "$name" ]] && unset "$name"; done < "$ENVF"
PGU=$(grep '^POSTGRES_USER=' "$ENVF" | cut -d= -f2-)
PGP=$(grep '^POSTGRES_PASSWORD=' "$ENVF" | cut -d= -f2-)
OWNER_PW=$(openssl rand -hex 16)
ok "env file with $(wc -l < "$ENVF") variables in the temp folder (mode 600)"

mkdir "$CERT_DIR" && chmod 700 "$CERT_DIR"
openssl req -x509 -newkey rsa:2048 -nodes -days 2 -keyout "$CERT_DIR/key.pem" -out "$CERT_DIR/cert.pem" \
    -subj "/CN=localhost" -addext "subjectAltName=DNS:localhost,IP:127.0.0.1" > "$WORK/openssl.txt" 2>&1 \
    || { cat "$WORK/openssl.txt"; fail "could not make the test certificate"; }
openssl x509 -noout -fingerprint -sha256 -in "$CERT_DIR/cert.pem" > "$WORK/cert.fp"
ok "self-signed certificate"

if [[ "$MODE" == --cleanup ]]; then OWNED=1; exit 0; fi

# --- Collisions: checked BEFORE anything is created. -------------------------------------------------------------
dc config --format json > "$WORK/config.json" 2> "$WORK/config.err" || { cat "$WORK/config.err"; fail "docker compose config failed"; }
helper check-config "$WORK/config.json" "$CERT_DIR" > "$WORK/names.txt" || exit 3
collisions=()
while read -r kind name; do
    case "$kind" in
        container) docker container inspect "$name" > /dev/null 2>&1 && collisions+=("container $name exists") ;;
        volume)    docker volume inspect "$name" > /dev/null 2>&1 && collisions+=("volume $name exists") ;;
        network)   docker network inspect "$name" > /dev/null 2>&1 && collisions+=("network $name exists") ;;
        port)      timeout 3 bash -c "exec 3<>/dev/tcp/127.0.0.1/$name" 2> /dev/null && collisions+=("port $name is in use") ;;
    esac
done < "$WORK/names.txt"
docker ps -aq --filter "label=com.docker.compose.project=$PROJECT" > "$WORK/project.txt"
[[ -s "$WORK/project.txt" ]] && collisions+=("containers of compose project $PROJECT exist")
for i in "$API_IMAGE" "$UI_IMAGE"; do docker image inspect "$i" > /dev/null 2>&1 && collisions+=("image $i exists"); done
docker network ls -q > "$WORK/nets.txt"
subnets=()
while read -r id; do
    docker network inspect -f '{{range .IPAM.Config}}{{.Subnet}} {{end}}' "$id" > "$WORK/net1.txt" 2> /dev/null || continue
    read -ra s < "$WORK/net1.txt" || true
    subnets+=("${s[@]}")
done < "$WORK/nets.txt"
if (( ${#subnets[@]} )) && helper overlaps "$SUBNET" "${subnets[@]}" > "$WORK/overlap.txt"; then
    collisions+=("subnet $SUBNET overlaps the Docker network subnet $(cat "$WORK/overlap.txt")")
fi
if (( ${#collisions[@]} )); then
    printf 'REFUSED: %s\n' "${collisions[@]}" >&2
    echo "Nothing was started or removed. Leftovers of an earlier smoke run: ops/ci/smoke.sh --cleanup." >&2
    echo "Other ports or subnet: CFCI2_HTTP_PORT, CFCI2_HTTPS_PORT, CFCI2_SUBNET." >&2
    exit 3
fi
ok "no collision: $(tr '\n' ' ' < "$WORK/names.txt")subnet $SUBNET"

# ---------------------------------------------------------------------------------------------------------------
OWNED=1
phase "build api image"
docker build --label cfci2.smoke=1 -t "$API_IMAGE" -f Api/Dockerfile Api
phase "build ui image"
docker build --label cfci2.smoke=1 -t "$UI_IMAGE" -f Ui/Dockerfile Ui

# ---------------------------------------------------------------------------------------------------------------
phase "start db + migrate"
dc up -d db
for _ in $(seq 60); do
    docker inspect -f '{{.State.Health.Status}}' cfci2_db > "$WORK/health.txt" 2> /dev/null || true
    [[ "$(cat "$WORK/health.txt")" == healthy ]] && break
    sleep 2
done
[[ "$(cat "$WORK/health.txt")" == healthy ]] || fail "db did not become healthy"
ok "db healthy"
dc up -d migrate
rc=$(timeout 600 docker wait cfci2_migrate) || fail "migrate did not finish"
dc logs --no-color migrate > "$WORK/migrate1.log" 2>&1 || true
[[ "$rc" == 0 ]] || fail "migrate exited with $rc"
ok "migrate (first run) exited 0"

phase "create client"
printf '%s\n' "$OWNER_PW" | dc run --rm -T migrate client create --code "$CLIENT" --name "CI smoke test" \
    --owner-login "$OWNER_LOGIN" --state-code "$STATE_CODE" --owner-password-stdin > "$WORK/client-create.log" 2>&1 \
    || fail "client create failed"
grep -q "Client $CLIENT (id [0-9]*) is ready in database $CLIENT_DB" "$WORK/client-create.log" \
    || fail "client create did not report the client as ready"
ok "client $CLIENT created in $CLIENT_DB with owner login $OWNER_LOGIN"

phase "start api + ui"
dc up -d api ui
# By host name, resolved to 127.0.0.1: Schannel (Windows' curl) matches only DNS names, never an IP, against the
# certificate. --cacert makes curl verify NGINX's certificate against the test's own: a wrong one fails the request.
BASE="https://localhost:$HTTPS_PORT"
CURL=(curl -sS --max-time 15 --cacert "$CERT_DIR/cert.pem"
      --resolve "localhost:$HTTPS_PORT:127.0.0.1" --resolve "localhost:$HTTP_PORT:127.0.0.1")
curl -V > "$WORK/curl-version.txt"
# Windows' curl uses Schannel: it also wants a revocation list that a self-signed certificate does not have.
grep -q Schannel "$WORK/curl-version.txt" && CURL+=(--ssl-no-revoke)
up=0
for _ in $(seq 90); do
    # restart: unless-stopped hides a crash behind a restart loop: one restart is already a failure here.
    for c in cfci2_api cfci2_ui; do
        docker inspect -f '{{.State.Status}} {{.RestartCount}}' "$c" > "$WORK/state.txt" 2> /dev/null || echo "missing 0" > "$WORK/state.txt"
        read -r state restarts < "$WORK/state.txt"
        [[ "$state" == running && "$restarts" == 0 ]] || [[ "$state" == created ]] \
            || fail "$c stopped during startup (state $state, $restarts restart(s)): see its log below"
    done
    code=$("${CURL[@]}" -o "$WORK/probe.out" -w '%{http_code}' "$BASE/api/auth/options" 2> "$WORK/probe.err") || code=000
    [[ "$code" == 200 ]] && { up=1; break; }
    sleep 2
done
[[ "$up" == 1 ]] || { cat "$WORK/probe.err" >&2; fail "the API did not answer through NGINX (last status $code)"; }
ok "API answers through NGINX on HTTPS"

# ---------------------------------------------------------------------------------------------------------------
phase "https checks"
# req <name> <curl args...>: saves headers (CR removed) to $WORK/<name>.h, body to <name>.b, prints the status.
req() {
    local n=$1; shift
    "${CURL[@]}" -D "$WORK/$n.hr" -o "$WORK/$n.b" -w '%{http_code}' "$@" > "$WORK/$n.code" \
        || fail "request $n failed (curl exit $?)"
    tr -d '\r' < "$WORK/$n.hr" > "$WORK/$n.h"
    cat "$WORK/$n.code"
}
header_has() { grep -qiE "$2" "$WORK/$1.h" || fail "$1: no header matching '$2'"; }
security_headers() {
    header_has "$1" '^x-content-type-options: nosniff$'
    header_has "$1" "^content-security-policy: frame-ancestors 'none'$"
    header_has "$1" '^x-frame-options: DENY$'
    header_has "$1" '^referrer-policy: no-referrer$'
    if grep -qiE '^server: .*[0-9]' "$WORK/$1.h"; then fail "$1: the Server header names a version"; fi
}

# The certificate NGINX serves is the one this test made (proves the mount, whatever curl's TLS library).
openssl s_client -connect "127.0.0.1:$HTTPS_PORT" -servername localhost < /dev/null > "$WORK/s_client.txt" 2>&1 || true
openssl x509 -noout -fingerprint -sha256 -in "$WORK/s_client.txt" > "$WORK/served.fp" 2> /dev/null \
    || fail "no certificate served on port $HTTPS_PORT"
cmp -s "$WORK/cert.fp" "$WORK/served.fp" || fail "NGINX serves a different certificate"
ok "NGINX serves the test certificate (TLS verified by curl against it)"

[[ "$(req page "$BASE/")" == 200 ]] || fail "GET / gave $(cat "$WORK/page.code")"
grep -q '<app-root' "$WORK/page.b" || fail "GET / is not the app's index.html"
header_has page '^content-type: text/html'
header_has page '^cache-control: no-cache$'
security_headers page
ok "GET / → 200, index.html, no-cache, security headers"

grep -oE 'main-[A-Za-z0-9_-]{8}\.js' "$WORK/page.b" > "$WORK/main.txt" || fail "index.html names no main-XXXXXXXX.js"
main=$(head -n 1 "$WORK/main.txt")
[[ "$(req mainjs "$BASE/$main")" == 200 ]] || fail "GET /$main gave $(cat "$WORK/mainjs.code")"
header_has mainjs '^content-type: (application|text)/javascript'
header_has mainjs '^cache-control: public, max-age=31536000, immutable$'
security_headers mainjs
ok "GET /$main → 200, JavaScript, cached for a year"

[[ "$(req spa "$BASE/sales/invoice/new")" == 200 ]] || fail "an app route gave $(cat "$WORK/spa.code")"
grep -q '<app-root' "$WORK/spa.b" || fail "an app route did not fall back to index.html"
ok "an app route falls back to index.html"

i_missing=0
for path in /no-such-script.js /main-ZZZZZZZZ.js /styles-ZZZZZZZZ.css /no-such.js.map; do
    n=missing$((++i_missing))
    [[ "$(req "$n" "$BASE$path")" == 404 ]] || fail "GET $path gave $(cat "$WORK/$n.code"), expected 404"
    if grep -q '<app-root' "$WORK/$n.b"; then fail "GET $path returned the app page"; fi
    security_headers "$n"
done
ok "missing scripts, styles and maps → 404 (not the page), with security headers"

[[ "$(req redirect "http://localhost:$HTTP_PORT/sales/x?y=1")" == 301 ]] || fail "HTTP gave $(cat "$WORK/redirect.code"), expected 301"
header_has redirect "^location: https://localhost:$HTTPS_PORT/sales/x\?y=1$"
ok "HTTP → 301 to the same path on HTTPS port $HTTPS_PORT"

[[ "$(req options "$BASE/api/auth/options")" == 200 ]] || fail "options gave $(cat "$WORK/options.code")"
security_headers options
if grep -qi '^content-encoding: gzip' "$WORK/options.h"; then fail "/api answers are gzip-compressed (BREACH)"; fi
ok "/api answers carry the security headers and are not compressed"

phase "sign-in checks"
printf '{"loginName":"%s","password":"%s"}' "$OWNER_LOGIN" "$OWNER_PW" > "$WORK/login.json"
[[ "$(req login -H 'Content-Type: application/json' --data-binary "@$WORK/login.json" "$BASE/api/auth/login")" == 200 ]] \
    || fail "sign-in gave $(cat "$WORK/login.code")"
helper get "$WORK/login.b" data.accessToken > "$WORK/token.txt" || fail "sign-in answered no access token"
header_has login '^set-cookie: cf_rt=[^;]+;.*secure'
header_has login '^set-cookie: cf_rt=[^;]+;.*httponly'
header_has login '^set-cookie: cf_rt=[^;]+;.*samesite=strict'
header_has login '^set-cookie: cf_rt=[^;]+;.*path=/api/auth'
security_headers login
ok "sign-in → 200, access token, refresh cookie Secure + HttpOnly + SameSite=Strict"

# The token goes in a header file, not on the command line (process list).
printf 'Authorization: Bearer %s\n' "$(cat "$WORK/token.txt")" > "$WORK/auth.hdr"
[[ "$(req me -H "@$WORK/auth.hdr" "$BASE/api/session/me")" == 200 ]] || fail "GET /api/session/me gave $(cat "$WORK/me.code")"
[[ "$(helper get "$WORK/me.b" data.databaseName)" == "$CLIENT_DB" ]] || fail "the session is not on database $CLIENT_DB"
[[ "$(helper get "$WORK/me.b" data.clientCode)" == "$CLIENT" ]] || fail "the session is not client $CLIENT"
ok "signed-in read /api/session/me → 200 on database $CLIENT_DB"

[[ "$(req anon "$BASE/api/session/me")" == 401 ]] || fail "GET /api/session/me without a token gave $(cat "$WORK/anon.code")"
ok "the same read without a token → 401"

printf '{"loginName":"%s","password":"%s"}' "$OWNER_LOGIN" "wrong-$OWNER_PW" > "$WORK/bad.json"
[[ "$(req bad -H 'Content-Type: application/json' --data-binary "@$WORK/bad.json" "$BASE/api/auth/login")" == 401 ]] \
    || fail "a wrong password gave $(cat "$WORK/bad.code"), expected 401"
if grep -q accessToken "$WORK/bad.b"; then fail "a wrong password got an access token"; fi
if grep -qi '^set-cookie: cf_rt=[^;]' "$WORK/bad.h"; then fail "a wrong password got a refresh cookie"; fi
ok "a wrong password → 401, no token, no cookie"

# ---------------------------------------------------------------------------------------------------------------
phase "D17: owner login refused"
# The same image and settings as api, but with the owner login: AppRoleCheck must stop it. --no-deps: the real api
# keeps running; `timeout`: if it started anyway, that is the failure (exit 124).
# The passwords reach compose through its environment (-e NAME without a value), never the command line.
rc=0
( export ConnectionStrings__Control="Host=db;Database=caratflow_control;Username=$PGU;Password=$PGP"
  export ConnectionStrings__ClientTemplate="Host=db;Username=$PGU;Password=$PGP"
  timeout 120 docker compose -p "$PROJECT" --project-directory "$repo" --env-file "$ENVF" \
      -f "$repo/docker-compose.prod.yml" -f "$repo/ops/ci/compose.ci.yml" \
      run --rm --no-deps -T -e ConnectionStrings__Control -e ConnectionStrings__ClientTemplate api ) \
    > "$WORK/owner-api.log" 2>&1 || rc=$?
[[ "$rc" == 124 ]] && fail "the API started with the owner login (it was still running after 120 s)"
[[ "$rc" != 0 ]] || fail "the API exited 0 with the owner login"
grep -q "The API's database login is not ready (D17)" "$WORK/owner-api.log" || fail "the API did not stop with the D17 check"
grep -q "is a superuser" "$WORK/owner-api.log" || fail "the D17 message does not name the superuser login"
grep -m 1 -A 2 "The API's database login is not ready (D17)" "$WORK/owner-api.log" > "$WORK/d17.txt" || true
helper redact "$ENVF" "$OWNER_PW" < "$WORK/d17.txt" | sed 's/^/       > /'
ok "the API refuses to start on the owner login (exit $rc, D17 message)"

phase "migrate again"
snapshot() { # <file>: schema (with grants) and journal of both databases
    : > "$1"
    for db in caratflow_control "$CLIENT_DB"; do
        dc exec -T db pg_dump -U "$PGU" -d "$db" --schema-only --no-comments > "$WORK/dump.sql" 2> "$WORK/dump.err" \
            || { cat "$WORK/dump.err"; fail "pg_dump $db failed"; }
        # pg_dump writes a random \restrict key into every dump: not part of the schema.
        grep -vE '^\\(un)?restrict ' "$WORK/dump.sql" >> "$1" || true
        dc exec -T db psql -U "$PGU" -d "$db" -Atc 'SELECT scriptname FROM public.schemaversions ORDER BY scriptname' \
            >> "$1" 2> "$WORK/dump.err" || { cat "$WORK/dump.err"; fail "journal of $db unreadable"; }
    done
}
snapshot "$WORK/before.txt"
grep -c '' "$WORK/before.txt" > "$WORK/before.lines"
dc run --rm -T migrate > "$WORK/migrate2.log" 2>&1 || fail "migrate (second run) failed"
snapshot "$WORK/after.txt"
if ! cmp -s "$WORK/before.txt" "$WORK/after.txt"; then
    diff "$WORK/before.txt" "$WORK/after.txt" | head -n 40 || true
    fail "the second migrate changed the schema, the grants or the journal"
fi
ok "second migrate exited 0; schema, grants and journal unchanged ($(cat "$WORK/before.lines") lines compared)"
# It sets caratflow_app's password again: the running API must keep working.
[[ "$(req me2 -H "@$WORK/auth.hdr" "$BASE/api/session/me")" == 200 ]] || fail "the API broke after the second migrate"
ok "the running API still answers after it"

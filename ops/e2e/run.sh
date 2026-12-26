#!/usr/bin/env bash
# Browser tests of the real app: builds both images, starts db + migrate + api + ui from docker-compose.prod.yml (with
# the override ops/e2e/compose.e2e.yml: everything named cfe2e), creates a client, and drives the app in Chromium at
# 1366x768 through NGINX on HTTPS, like a cashier. Docker, bash, openssl and node (npm) are needed.
#   ops/e2e/run.sh [-- <playwright args>]  everything: build, start, test, clean up (exit 0 passed, 1 failed, 3 refused)
#   ops/e2e/run.sh up                      build and start, keep it running (for writing tests); state in ops/e2e/.state
#   ops/e2e/run.sh test [-- <args>]        run the tests against a stack started with `up`
#   ops/e2e/run.sh --cleanup               remove what `up` or an interrupted run left behind (only cfe2e objects)
# Optional: CFE2E_HTTP_PORT (38280), CFE2E_HTTPS_PORT (38643), CFE2E_SUBNET (172.31.232.0/24), CFE2E_BUILD=0 (reuse
# the cfe2e images of an earlier `up`; never another image).
#
# It never touches anything that is not its own: before it creates anything it checks the merged compose config
# (every container, volume and network is cfe2e_*), that none of those names exists yet, that its ports are free
# and that its subnet overlaps no Docker network; if one check fails it stops (exit 3) without removing anything.
# Cleanup removes objects by exact name only (never a prune). The env file (random throwaway secrets), the owner
# password and the certificate live in a temp folder outside the repo, deleted by the cleanup.
# All test data is made up and entered through the app's screens or its API, never with SQL.
set -Eeuo pipefail
export MSYS_NO_PATHCONV=1
winpath() { if command -v cygpath >/dev/null 2>&1; then cygpath -m "$1"; else printf '%s\n' "$1"; fi; }

here=$(winpath "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)")
repo=$(winpath "$(cd "$here/../.." && pwd)")
cd "$repo"

readonly PROJECT=cfe2e
readonly API_IMAGE=cfe2e-caratflow:api UI_IMAGE=cfe2e-caratflow:ui
readonly CLIENT=E2ESHOP CLIENT_DB=cf_e2eshop OWNER_LOGIN=e2e.owner STATE_CODE=24
readonly CONTAINERS=(cfe2e_db cfe2e_migrate cfe2e_api cfe2e_ui cfe2e_backup cfe2e_offsite)
readonly VOLUMES=(cfe2e_pgdata cfe2e_offsite_state)
readonly NETWORKS=(cfe2e_internal_network cfe2e_offsite_network)
HTTP_PORT=${CFE2E_HTTP_PORT:-38280}
HTTPS_PORT=${CFE2E_HTTPS_PORT:-38643}
SUBNET=${CFE2E_SUBNET:-172.31.232.0/24}
PROXY_IP=${SUBNET%.*}.10
STATE="$here/.state"

MODE=run
case "${1:-}" in
    up|test|--cleanup) MODE=$1; shift ;;
    --) ;;
    "") ;;
    *) echo "usage: run.sh [up|test|--cleanup] [-- <playwright args>]" >&2; exit 2 ;;
esac
[[ "${1:-}" == -- ]] && shift
PW_ARGS=("$@")

OWNED=0 WORK="" ENVF=""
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
        -f "$repo/docker-compose.prod.yml" -f "$here/compose.e2e.yml" "$@"
}
helper() { node "$here/lib/e2e-helpers.mjs" "$@"; }

save_logs() { # docker logs of the stack into the test results folder, secrets hidden
    mkdir -p "$here/test-results"
    dc logs --no-color --timestamps db migrate api ui > "$WORK/logs.raw" 2>&1 || true
    helper redact "$ENVF" "$(cat "$WORK/owner.pw" 2> /dev/null)" < "$WORK/logs.raw" > "$here/test-results/stack.log" 2> /dev/null \
        || echo "(logs could not be redacted, so they are not kept)" > "$here/test-results/stack.log"
}

remove_own() { # by exact name only: never a prune, never another project's objects
    if [[ -n "$ENVF" && -f "$ENVF" ]]; then
        dc --profile cfe2e-never down --volumes --remove-orphans --timeout 10 > "$WORK/down.txt" 2>&1 || true
    fi
    local c v n i
    for c in "${CONTAINERS[@]}"; do docker container inspect "$c" > /dev/null 2>&1 && docker rm -f "$c" > /dev/null; done
    for v in "${VOLUMES[@]}"; do docker volume inspect "$v" > /dev/null 2>&1 && docker volume rm "$v" > /dev/null; done
    for n in "${NETWORKS[@]}"; do docker network inspect "$n" > /dev/null 2>&1 && docker network rm "$n" > /dev/null; done
    for i in "$API_IMAGE" "$UI_IMAGE"; do docker image inspect "$i" > /dev/null 2>&1 && docker image rm "$i" > /dev/null; done
    local left=""
    for c in "${CONTAINERS[@]}"; do docker container inspect "$c" > /dev/null 2>&1 && left+=" container:$c"; done
    for v in "${VOLUMES[@]}"; do docker volume inspect "$v" > /dev/null 2>&1 && left+=" volume:$v"; done
    for n in "${NETWORKS[@]}"; do docker network inspect "$n" > /dev/null 2>&1 && left+=" network:$n"; done
    for i in "$API_IMAGE" "$UI_IMAGE"; do docker image inspect "$i" > /dev/null 2>&1 && left+=" image:$i"; done
    [[ -z "$left" ]] || { echo "cleanup: still there:$left" >&2; return 1; }
    ok "nothing of cfe2e is left"
}

cleanup() {
    local rc=$?
    trap '' INT TERM
    trap - ERR
    set +e
    if [[ "$MODE" == run && "$OWNED" == 1 ]]; then
        save_logs
        phase "cleanup (only cfe2e)"
        remove_own || { [[ "$rc" == 0 ]] && rc=1; }
        [[ -n "$WORK" && "$(basename "$WORK")" == cfe2e.* ]] && rm -rf "$WORK"
    elif [[ "$MODE" == up && "$OWNED" == 1 && "$rc" != 0 ]]; then
        echo "up failed: cleaning up" >&2
        remove_own
        [[ -n "$WORK" && "$(basename "$WORK")" == cfe2e.* ]] && rm -rf "$WORK"
        rm -rf "$STATE"
    fi
    if [[ "$MODE" == run ]]; then
        [[ -n "$PHASE" ]] && TIMES+=("$PHASE|$((SECONDS - PHASE_START))")
        echo; echo "Durations:"
        local t; for t in "${TIMES[@]}"; do printf '  %-28s %5ss\n' "${t%%|*}" "${t##*|}"; done
        printf '  %-28s %5ss\n' total "$((SECONDS - START))"
        [[ "$rc" == 0 ]] && echo "E2E PASSED" || echo "E2E FAILED (exit $rc)" >&2
    fi
    exit "$rc"
}
trap cleanup EXIT
trap 'echo "interrupted" >&2; exit 130' INT TERM

run_tests() {
    phase "playwright"
    ( cd "$here"
      if [[ ! -d node_modules/@playwright/test ]]; then npm ci --no-audit --no-fund; fi
      # Chromium in the folder's own cache (git-ignored), not in the user's profile.
      export PLAYWRIGHT_BROWSERS_PATH="$here/.cache/ms-playwright"
      npx playwright install chromium > "$WORK/pw-install.log" 2>&1 || { cat "$WORK/pw-install.log"; exit 1; }
      export E2E_BASE_URL="https://localhost:$HTTPS_PORT" E2E_OWNER_LOGIN="$OWNER_LOGIN" E2E_WORK="$WORK"
      E2E_OWNER_PASSWORD=$(cat "$WORK/owner.pw"); export E2E_OWNER_PASSWORD
      local rc=0
      npx playwright test "${PW_ARGS[@]}" || rc=$?
      # A known-bug test counts only if it failed at its bug's own check.
      if [[ -f test-results/results.json ]]; then node lib/known-bugs.mjs test-results/results.json || rc=1; fi
      exit "$rc" )
}

# ---------------------------------------------------------------------------------------------------------------
if [[ "$MODE" == test ]]; then
    [[ -f "$STATE/work" ]] || fail "no running stack: start one with ops/e2e/run.sh up"
    WORK=$(cat "$STATE/work"); ENVF="$WORK/e2e.env"
    HTTPS_PORT=$(grep '^UI_HTTPS_PORT=' "$ENVF" | cut -d= -f2-)
    run_tests
    exit 0
fi
if [[ "$MODE" == --cleanup ]]; then
    if [[ -f "$STATE/work" ]]; then WORK=$(cat "$STATE/work"); ENVF="$WORK/e2e.env"; fi
    remove_own
    [[ -n "$WORK" && "$(basename "$WORK")" == cfe2e.* ]] && rm -rf "$WORK"
    rm -rf "$STATE"
    exit 0
fi

phase "preflight"
for tool in docker openssl node npm; do command -v "$tool" > /dev/null || fail "$tool is not installed"; done
docker info > /dev/null 2>&1 || fail "Docker is not running"
[[ -f "$STATE/work" ]] && { echo "REFUSED: a stack from 'run.sh up' is still there: ops/e2e/run.sh --cleanup" >&2; exit 3; }

base=$(winpath "${TMPDIR:-${TEMP:-/tmp}}")
WORK=$(winpath "$(mktemp -d "$base/cfe2e.XXXXXX")")
case "$WORK/" in "$repo"/*) fail "the temp folder $WORK is inside the repository" ;; esac
chmod 700 "$WORK"
ENVF="$WORK/e2e.env"
CERT_DIR="$WORK/certs"
# ops/ci/make-env.sh fills every variable of .env.example with a throwaway value; it takes its ports and names from
# CFCI2_* variables. Its DOCKERHUB_USER/APP_VERSION are unused: compose.e2e.yml names the images.
CFCI2_HTTP_PORT=$HTTP_PORT CFCI2_HTTPS_PORT=$HTTPS_PORT CFCI2_SUBNET=$SUBNET CFCI2_PROXY_IP=$PROXY_IP \
    CFCI2_CLIENT_CODE=$CLIENT bash "$repo/ops/ci/make-env.sh" "$repo/.env.example" "$ENVF"
sed -i 's/^POSTGRES_USER=.*/POSTGRES_USER=cfe2e_owner/' "$ENVF"
echo "CFE2E_CERT_DIR=$CERT_DIR" >> "$ENVF"
# The production limit is one sign-in request a second per address. Here some thirty people sign in from one address within
# three minutes, and a fast machine ran into it (429). Only that number is changed, in a copy.
NGINX_CONF="$WORK/nginx.conf"
sed 's/zone=auth:10m rate=60r\/m;/zone=auth:10m rate=6000r\/m;/' "$repo/Ui/nginx.conf" > "$NGINX_CONF"
grep -q 'rate=6000r/m;' "$NGINX_CONF" || fail "the sign-in limit was not found in Ui/nginx.conf"
echo "CFE2E_NGINX_CONF=$NGINX_CONF" >> "$ENVF"
while IFS='=' read -r name _; do [[ -n "$name" ]] && unset "$name"; done < "$ENVF"
openssl rand -hex 16 > "$WORK/owner.pw"
mkdir "$CERT_DIR" && chmod 700 "$CERT_DIR"
openssl req -x509 -newkey rsa:2048 -nodes -days 2 -keyout "$CERT_DIR/key.pem" -out "$CERT_DIR/cert.pem" \
    -subj "/CN=localhost" -addext "subjectAltName=DNS:localhost,IP:127.0.0.1" > "$WORK/openssl.txt" 2>&1 \
    || { cat "$WORK/openssl.txt"; fail "could not make the test certificate"; }
ok "throwaway env file, owner password and certificate in $WORK"

# --- Collisions: checked BEFORE anything is created. -------------------------------------------------------------
dc config --format json > "$WORK/config.json" 2> "$WORK/config.err" || { cat "$WORK/config.err"; fail "docker compose config failed"; }
helper check-config "$WORK/config.json" "$CERT_DIR" "$NGINX_CONF" > "$WORK/names.txt" || exit 3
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
if [[ "${CFE2E_BUILD:-1}" != 0 ]]; then
    for i in "$API_IMAGE" "$UI_IMAGE"; do docker image inspect "$i" > /dev/null 2>&1 && collisions+=("image $i exists"); done
fi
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
    echo "Nothing was started or removed. Leftovers of an earlier run: ops/e2e/run.sh --cleanup." >&2
    rm -rf "$WORK"
    exit 3
fi
ok "no collision: $(tr '\n' ' ' < "$WORK/names.txt")subnet $SUBNET"

# ---------------------------------------------------------------------------------------------------------------
OWNED=1
if [[ "$MODE" == up ]]; then mkdir -p "$STATE"; echo "$WORK" > "$STATE/work"; fi
if [[ "${CFE2E_BUILD:-1}" != 0 ]]; then
    phase "build api image"
    docker build --label cfe2e=1 -t "$API_IMAGE" -f Api/Dockerfile Api > "$WORK/build-api.log" 2>&1 || { tail -n 40 "$WORK/build-api.log"; fail "api image"; }
    phase "build ui image"
    docker build --label cfe2e=1 -t "$UI_IMAGE" -f Ui/Dockerfile Ui > "$WORK/build-ui.log" 2>&1 || { tail -n 40 "$WORK/build-ui.log"; fail "ui image"; }
else
    for i in "$API_IMAGE" "$UI_IMAGE"; do docker image inspect "$i" > /dev/null 2>&1 || fail "CFE2E_BUILD=0 but $i is missing"; done
fi

phase "start db + migrate"
dc up -d db > "$WORK/up-db.txt" 2>&1 || { cat "$WORK/up-db.txt"; fail "db did not start"; }
# Wait for the state, not for a time: healthy, or give up after a generous bound.
for _ in $(seq 90); do
    docker inspect -f '{{.State.Health.Status}}' cfe2e_db > "$WORK/health.txt" 2> /dev/null || true
    [[ "$(cat "$WORK/health.txt")" == healthy ]] && break
    sleep 1
done
[[ "$(cat "$WORK/health.txt")" == healthy ]] || fail "db did not become healthy"
dc up -d migrate > "$WORK/up-migrate.txt" 2>&1 || { cat "$WORK/up-migrate.txt"; fail "migrate did not start"; }
rc=$(timeout 600 docker wait cfe2e_migrate) || fail "migrate did not finish"
[[ "$rc" == 0 ]] || { dc logs --no-color migrate | tail -n 40; fail "migrate exited with $rc"; }
ok "db healthy, migrate exited 0"

phase "create client"
dc run --rm -T migrate client create --code "$CLIENT" --name "E2E Test Jewellers" \
    --owner-login "$OWNER_LOGIN" --state-code "$STATE_CODE" --owner-password-stdin < "$WORK/owner.pw" > "$WORK/client-create.log" 2>&1 \
    || { cat "$WORK/client-create.log"; fail "client create failed"; }
grep -q "Client $CLIENT (id [0-9]*) is ready in database $CLIENT_DB" "$WORK/client-create.log" || fail "client create did not report the client as ready"
ok "client $CLIENT in $CLIENT_DB, owner login $OWNER_LOGIN"

phase "start api + ui"
dc up -d api ui > "$WORK/up-api.txt" 2>&1 || { cat "$WORK/up-api.txt"; fail "api/ui did not start"; }
up=0
for _ in $(seq 120); do
    for c in cfe2e_api cfe2e_ui; do
        docker inspect -f '{{.State.Status}} {{.RestartCount}}' "$c" > "$WORK/state.txt" 2> /dev/null || echo "missing 0" > "$WORK/state.txt"
        read -r st restarts < "$WORK/state.txt"
        [[ "$st" == running && "$restarts" == 0 ]] || [[ "$st" == created ]] || fail "$c stopped during startup ($st, $restarts restarts)"
    done
    code=$(helper status "https://localhost:$HTTPS_PORT/api/auth/options" "$CERT_DIR/cert.pem") || code=000
    [[ "$code" == 200 ]] && { up=1; break; }
    sleep 1
done
[[ "$up" == 1 ]] || fail "the API did not answer through NGINX (last status $code)"
ok "app answers on https://localhost:$HTTPS_PORT"

if [[ "$MODE" == up ]]; then
    echo "Running. Tests: ops/e2e/run.sh test   Stop: ops/e2e/run.sh --cleanup"
    exit 0
fi
run_tests

#!/usr/bin/env bash
# Tests for the CI scripts in ops/ci, on the saved example outputs in ops/ci/fixtures (no network, no Docker).
#   ops/ci/test-ci-scripts.sh      exit 0 = every case gave the expected result
# Runs in CI before the smoke test and the package check, and locally with bash, node and openssl.
set -uo pipefail
export MSYS_NO_PATHCONV=1
winpath() { if command -v cygpath >/dev/null 2>&1; then cygpath -m "$1"; else printf '%s\n' "$1"; fi; }
here=$(winpath "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)")
fx="$here/fixtures"
work=$(winpath "$(mktemp -d "$(winpath "${RUNNER_TEMP:-${TMPDIR:-/tmp}}")/cfci2-test.XXXXXX")") || exit 1
trap 'rm -rf "$work"' EXIT
failures=0

# expect <wanted exit code> <name> <command...>: the command's output is kept in a file and shown only on a mismatch.
expect() {
    local want=$1 name=$2; shift 2
    "$@" > "$work/out.txt" 2>&1
    local got=$?
    if [[ "$got" == "$want" ]]; then
        printf '  ok   %-58s exit %s\n' "$name" "$got"
    else
        printf '  FAIL %-58s exit %s, expected %s\n' "$name" "$got" "$want"
        sed 's/^/       | /' "$work/out.txt"
        failures=$((failures + 1))
    fi
}
# contains <name> <fixed text>: the last expect's output contains the text.
contains() {
    if grep -qF -- "$2" "$work/out.txt"; then printf '  ok   %-58s\n' "$1"
    else printf '  FAIL %-58s (no "%s")\n' "$1" "$2"; failures=$((failures + 1)); fi
}

npm_check() { node "$here/npm-audit-check.mjs" "$@"; }
nuget_check() { node "$here/dotnet-vuln-check.mjs" "$@"; }

echo "npm-audit-check.mjs"
expect 1 "high in a shipped package fails"            npm_check "$fx/npm-shipped-high.json" "$fx/npm-all-high.json"
contains "  …names the package and the advisory"     "| @angular/core | high | yes | yes | **fails** | https://github.com/advisories/GHSA-test-fixt-0001 |"
contains "  …reports the tool's critical, not failing" "| minimatch | critical | no | no | reported (tool only) |"
expect 0 "critical only in build/lint tools passes"   npm_check "$fx/npm-shipped-clean.json" "$fx/npm-all-tools-critical.json"
contains "  …and still reports them"                  "Build and lint tools (devDependencies only, reported): 2 package(s)."
expect 0 "nothing found passes"                       npm_check "$fx/npm-shipped-clean.json" "$fx/npm-shipped-clean.json"
expect 2 "npm error (no network) is a failure"        npm_check "$fx/npm-error.json" "$fx/npm-shipped-clean.json"
expect 2 "empty output is a failure"                  npm_check "$fx/empty.json" "$fx/npm-shipped-clean.json"
expect 2 "missing file is a failure"                  npm_check "$work/nope.json" "$fx/npm-shipped-clean.json"
expect 2 "non-audit JSON is a failure"                npm_check "$fx/dotnet-vuln-clean.json" "$fx/npm-shipped-clean.json"
printf '{"auditReportVersion":2,"vulnerabilities":{},"metadata":{"vulnerabilities":{"high":1,"total":1}}}' > "$work/mismatch.json"
expect 2 "counts that disagree with the list fail"    npm_check "$work/mismatch.json" "$fx/npm-shipped-clean.json"
echo "## summary" > "$work/summary.md"
expect 1 "--summary appends to the step summary"      npm_check "$fx/npm-shipped-high.json" "$fx/npm-all-high.json" --summary "$work/summary.md"
cp "$work/summary.md" "$work/out.txt"; contains "  …summary file has the result" "### npm packages: FAILED"

echo "dotnet-vuln-check.mjs"
expect 1 "High (transitive) in the API project fails" nuget_check "$fx/dotnet-vuln-high.json" "$fx/dotnet-packages.json"
contains "  …names it"                               "| CaratFlow.Api | Test.Fixture.TransitivePackage | 2.0.0 | transitive | High | **fails** |"
contains "  …reports the API's Moderate"             "| CaratFlow.Api | Test.Fixture.ShippedPackage | 1.0.0 | direct | Moderate | reported |"
contains "  …reports the test project's Critical"    "| CaratFlow.Api.Tests | Test.Fixture.ToolPackage | 1.0.0 | transitive | Critical | reported (test only) |"
expect 0 "Critical only in the test project passes"   nuget_check "$fx/dotnet-vuln-tests-only.json" "$fx/dotnet-packages.json"
expect 0 "clean report passes"                        nuget_check "$fx/dotnet-vuln-clean.json" "$fx/dotnet-packages.json"
expect 2 "a project missing from the report fails"    nuget_check "$fx/dotnet-vuln-missing-project.json" "$fx/dotnet-packages.json"
expect 2 "a problem reported by dotnet fails"         nuget_check "$fx/dotnet-vuln-problem.json" "$fx/dotnet-packages.json"
expect 2 "empty output (no network) fails"            nuget_check "$fx/empty.json" "$fx/dotnet-packages.json"
expect 2 "a list without --vulnerable fails"          nuget_check "$fx/dotnet-packages.json" "$fx/dotnet-packages.json"
expect 2 "npm JSON instead of dotnet's fails"         nuget_check "$fx/npm-shipped-clean.json" "$fx/dotnet-packages.json"

echo "make-env.sh"
gen() { CFCI2_HTTP_PORT=18080 CFCI2_HTTPS_PORT=18443 CFCI2_SUBNET=172.31.231.0/24 CFCI2_PROXY_IP=172.31.231.10 \
        CFCI2_CLIENT_CODE=SMOKE bash "$here/make-env.sh" "$@"; }
val() { grep "^$1=" "$2" | cut -d= -f2-; }
expect 0 "a later .env.example (new variables) works"  gen "$fx/env-example-later.txt" "$work/later.env"
cp "$work/later.env" "$work/out.txt"
contains "  …a new password gets a new value"         "OFFSITE_REPO_PASSWORD="
contains "  …a new non-secret keeps the example"      "OFFSITE_BUCKET=s3://example-bucket/path"
contains "  …a new time keeps the example"            "OFFSITE_AT_IST=03:30"
contains "  …test ports"                              "UI_HTTPS_PORT=18443"
check_random() { # <name>: not the example value, and differs between two runs
    local a b; a=$(val "$1" "$work/later.env"); b=$(val "$1" "$work/later2.env")
    if [[ -n "$a" && "$a" != replace_with* && "$a" != abc && "$a" != "$b" ]]; then printf '  ok   %-58s\n' "  …$1 is random"
    else printf '  FAIL %-58s\n' "  …$1 is random"; failures=$((failures + 1)); fi
}
gen "$fx/env-example-later.txt" "$work/later2.env" > /dev/null 2>&1
for n in POSTGRES_PASSWORD APP_DB_PASSWORD JWT_SIGNING_KEY PAN_KEY_1 PAN_HMAC_KEY \
         OFFSITE_REPO_PASSWORD OFFSITE_S3_SECRET OFFSITE_ENCRYPTION_KEY; do check_random "$n"; done
expect 0 "the real .env.example works"                 gen "$here/../../.env.example" "$work/real.env"
grep -v '^OFFSITE' "$fx/env-example-later.txt" | grep -v '^JWT_SIGNING_KEY' > "$work/nojwt.txt"
expect 1 "an example without JWT_SIGNING_KEY is refused" gen "$work/nojwt.txt" "$work/nojwt.env"

echo "smoke-helpers.mjs"
expect 0 "overlapping subnets are found"   node "$here/smoke-helpers.mjs" overlaps 172.31.231.0/24 172.17.0.0/16 172.31.0.0/16
expect 1 "separate subnets are not"        node "$here/smoke-helpers.mjs" overlaps 172.31.231.0/24 172.17.0.0/16 172.30.0.0/24 fd00::/64
printf 'POSTGRES_PASSWORD=supersecret1\nAPP_DB_PASSWORD=abc+/defgh=\nUI_PORT=18080\n' > "$work/r.env"
printf 'conn Password=supersecret1; app abc+/defgh= ext extra-secret-1 port 18080\n' > "$work/r.in"
expect 0 "redact runs"                     bash -c "node '$here/smoke-helpers.mjs' redact '$work/r.env' extra-secret-1 < '$work/r.in'"
contains "  …hides passwords, keeps the rest" "conn Password=[hidden]; app [hidden] ext [hidden] port 18080"

echo
if (( failures )); then echo "$failures CASE(S) FAILED"; exit 1; fi
echo "ALL CI SCRIPT TESTS PASSED"

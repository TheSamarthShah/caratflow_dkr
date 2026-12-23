#!/usr/bin/env bash
# Weekly package check (workflow packages.yml), also runnable on a developer machine: needs node/npm and the .NET SDK.
#   ops/ci/packages-check.sh
# npm: shipped packages (dependencies → the shop's browser) fail from high; build/lint tools are only reported.
# NuGet: shipped projects fail from High; *.Tests projects are only reported.
# It only reads: no `npm audit fix`, no package update, no pull request. `dotnet restore` writes only obj/.
# Exit: 0 = passed, 1 = a finding at or above the limit, 2 = a check could not run (that is never "all fine").
# Both checks always run; the worse result wins. The decisions are made by npm-audit-check.mjs and
# dotnet-vuln-check.mjs on the saved JSON (the commands' own exit codes say nothing about findings).
set -uo pipefail
export MSYS_NO_PATHCONV=1
winpath() { if command -v cygpath >/dev/null 2>&1; then cygpath -m "$1"; else printf '%s\n' "$1"; fi; }

repo=$(winpath "$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)")
cd "$repo" || exit 2
base=$(winpath "${RUNNER_TEMP:-${TMPDIR:-/tmp}}")
work=$(winpath "$(mktemp -d "$base/cfci2-packages.XXXXXX")") || exit 2
trap 'rm -rf "$work"' EXIT
summary=(); [[ -n "${GITHUB_STEP_SUMMARY:-}" ]] && summary=(--summary "$GITHUB_STEP_SUMMARY")

result=0
worse() { (( $1 > result )) && result=$1; return 0; }

echo "== npm audit (Ui/)"
# Reads Ui/package-lock.json only; needs no node_modules. Exit codes ignored on purpose: see above.
(cd Ui && npm audit --omit=dev --json) > "$work/npm-shipped.json" 2> "$work/npm-shipped.err"
(cd Ui && npm audit --json) > "$work/npm-all.json" 2> "$work/npm-all.err"
cat "$work/npm-shipped.err" "$work/npm-all.err"
node ops/ci/npm-audit-check.mjs "$work/npm-shipped.json" "$work/npm-all.json" "${summary[@]}"
worse $?

echo
echo "== dotnet list package --vulnerable (Api/)"
sln=Api/CaratFlow.Api.slnx
if ! dotnet restore "$sln" > "$work/restore.txt" 2>&1; then
    cat "$work/restore.txt"
    echo "### NuGet packages: CHECK FAILED" ; echo "dotnet restore failed, so the packages could not be checked."
    [[ -n "${GITHUB_STEP_SUMMARY:-}" ]] && printf '### NuGet packages: CHECK FAILED\ndotnet restore failed.\n\n' >> "$GITHUB_STEP_SUMMARY"
    worse 2
else
    dotnet list "$sln" package --include-transitive --format json > "$work/nuget-all.json" 2> "$work/nuget-all.err"
    rc_all=$?
    dotnet list "$sln" package --vulnerable --include-transitive --format json > "$work/nuget-vuln.json" 2> "$work/nuget-vuln.err"
    rc_vuln=$?
    cat "$work/nuget-all.err" "$work/nuget-vuln.err"
    if (( rc_all != 0 || rc_vuln != 0 )); then
        # dotnet failed outright (e.g. a source unreachable): still let the checker explain, but it is a failure.
        echo "dotnet list exited $rc_all / $rc_vuln"
        node ops/ci/dotnet-vuln-check.mjs "$work/nuget-vuln.json" "$work/nuget-all.json" "${summary[@]}"
        worse 2
    else
        node ops/ci/dotnet-vuln-check.mjs "$work/nuget-vuln.json" "$work/nuget-all.json" "${summary[@]}"
        worse $?
    fi
fi

echo
case $result in
    0) echo "PACKAGE CHECK PASSED" ;;
    1) echo "PACKAGE CHECK FAILED: a vulnerable package at or above the limit (see above)" ;;
    *) echo "PACKAGE CHECK FAILED: a check could not run" ;;
esac
exit "$result"

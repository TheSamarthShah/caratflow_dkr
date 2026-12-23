#!/usr/bin/env bash
# Writes a throwaway env file for the CI smoke test from .env.example.
#   make-env.sh <path/to/.env.example> <output file>
# Every variable name comes from .env.example, so a variable added there later still gets a value:
#   - known names (below) get test values: random secrets, the smoke test's own ports, subnet and image names;
#   - an unknown name that looks like a password (PASSWORD, PASSWD, SECRET, TOKEN) gets a random value;
#   - an unknown name whose example value is a placeholder (replace_with_...) gets a random base64 key, because
#     the API refuses placeholders and every key in this repo is base64 of 32 random bytes;
#   - anything else keeps the example's value.
# Ports, subnet and proxy IP come from the caller's environment (smoke.sh picks them):
#   CFCI2_HTTP_PORT, CFCI2_HTTPS_PORT, CFCI2_SUBNET, CFCI2_PROXY_IP, CFCI2_CLIENT_CODE
# The output holds secrets: it is created with mode 600 and must live outside the repository.
set -euo pipefail

example=${1:?usage: make-env.sh <.env.example> <output>}
out=${2:?usage: make-env.sh <.env.example> <output>}
: "${CFCI2_HTTP_PORT:?}" "${CFCI2_HTTPS_PORT:?}" "${CFCI2_SUBNET:?}" "${CFCI2_PROXY_IP:?}" "${CFCI2_CLIENT_CODE:?}"

[[ -r "$example" ]] || { echo "make-env: cannot read $example" >&2; exit 1; }

hex() { openssl rand -hex "$1"; }        # [0-9a-f] only: safe in a connection string and a shell
b64() { openssl rand -base64 "$1"; }     # the format .env.example asks for (no ';', so safe in a connection string)

value_for() { # <name> <example value>
    case "$1" in
        DOCKERHUB_USER)      echo cfci2 ;;            # images are built locally and tagged by the override; never pushed
        APP_VERSION)         echo smoke ;;
        POSTGRES_USER)       echo cfci2_owner ;;
        POSTGRES_PASSWORD)   hex 24 ;;
        POSTGRES_DB)         echo caratflow ;;
        APP_DB_PASSWORD)     b64 24 ;;
        UI_PORT)             echo "$CFCI2_HTTP_PORT" ;;
        UI_HTTPS_PORT)       echo "$CFCI2_HTTPS_PORT" ;;
        PAN_ACTIVE_KEY_ID)   echo 1 ;;
        PAN_KEY_1|PAN_HMAC_KEY|JWT_SIGNING_KEY) b64 32 ;;
        CLIENT_CODE)         echo "$CFCI2_CLIENT_CODE" ;;
        INTERNAL_SUBNET)     echo "$CFCI2_SUBNET" ;;
        UI_PROXY_IP)         echo "$CFCI2_PROXY_IP" ;;
        *PASSWORD*|*PASSWD*|*SECRET*|*TOKEN*) hex 24 ;;
        *) if [[ "$2" == replace_with* ]]; then b64 32; else printf '%s\n' "$2"; fi ;;
    esac
}

umask 077
tmp="$out.tmp"
: > "$tmp"
seen=" "
# Lines like NAME=value (no leading spaces, no 'export'); comments and blank lines are skipped.
# The file may have CRLF line ends (a Windows checkout): strip the CR.
while IFS= read -r line || [[ -n "$line" ]]; do
    line=${line%$'\r'}
    [[ "$line" =~ ^([A-Za-z_][A-Za-z0-9_]*)=(.*)$ ]] || continue
    name=${BASH_REMATCH[1]} example_value=${BASH_REMATCH[2]}
    [[ "$seen" == *" $name "* ]] && continue     # first one wins, like compose
    seen+="$name "
    printf '%s=%s\n' "$name" "$(value_for "$name" "$example_value")" >> "$tmp"
done < "$example"

# The smoke test needs these even if .env.example ever drops them.
for required in POSTGRES_USER POSTGRES_PASSWORD POSTGRES_DB APP_DB_PASSWORD JWT_SIGNING_KEY PAN_KEY_1 PAN_HMAC_KEY \
                CLIENT_CODE UI_PORT UI_HTTPS_PORT INTERNAL_SUBNET UI_PROXY_IP; do
    grep -q "^$required=" "$tmp" || { echo "make-env: .env.example has no $required" >&2; rm -f "$tmp"; exit 1; }
done
mv "$tmp" "$out"

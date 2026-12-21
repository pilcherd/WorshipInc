#!/bin/bash
set -euo pipefail
umask 077
: "${ASC_KEY_ID:?Missing App Store Connect key ID}" "${ASC_ISSUER_ID:?Missing issuer ID}"
: "${ASC_KEY_BASE64:?Missing App Store Connect private key}"
[[ "$ASC_KEY_ID" =~ ^[A-Za-z0-9]+$ ]] || exit 1
key_dir="$HOME/.appstoreconnect/private_keys"
mkdir -p "$key_dir"
key="$key_dir/AuthKey_${ASC_KEY_ID}.p8"
trap 'rm -f "$key"' EXIT
printf '%s' "$ASC_KEY_BASE64" | base64 -D > "$key"
unset ASC_KEY_BASE64
args=(--file "$RUNNER_TEMP/WorshipInc.ipa" --type ios --apiKey "$ASC_KEY_ID" --apiIssuer "$ASC_ISSUER_ID")
xcrun altool --validate-app "${args[@]}"
xcrun altool --upload-app "${args[@]}"

#!/bin/bash
set -euo pipefail
umask 077
: "${IOS_P12_BASE64:?Missing distribution certificate}" "${IOS_P12_PASSWORD:?Missing certificate password}"
: "${IOS_PROFILE_BASE64:?Missing App Store provisioning profile}" "${RUNNER_TEMP:?Run on a GitHub-hosted Mac}"
[[ "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ && "$BUILD_NUMBER" =~ ^[1-9][0-9]*$ ]] ||
    { echo "Use a three-part version and a positive build number."; exit 1; }

work=$(mktemp -d "$RUNNER_TEMP/signing.XXXXXX")
keychain="$work/signing.keychain-db"
password=$(openssl rand -hex 32)
profile=""
cleanup() {
    security delete-keychain "$keychain" 2>/dev/null || true
    if [[ -n "$profile" ]]; then rm -f "$profile"; fi
    rm -f "$work/cert.p12" "$work/profile.mobileprovision" "$work/profile.plist"
}
trap cleanup EXIT
printf '%s' "$IOS_P12_BASE64" | base64 -D > "$work/cert.p12"
printf '%s' "$IOS_PROFILE_BASE64" | base64 -D > "$work/profile.mobileprovision"
security cms -D -i "$work/profile.mobileprovision" > "$work/profile.plist"
uuid=$(/usr/libexec/PlistBuddy -c 'Print :UUID' "$work/profile.plist")
app_id=$(/usr/libexec/PlistBuddy -c 'Print :Entitlements:application-identifier' "$work/profile.plist")
[[ "$app_id" == *.com.worshipinc.next ]] || { echo "Wrong provisioning profile for com.worshipinc.next"; exit 1; }
profiles="$HOME/Library/Developer/Xcode/UserData/Provisioning Profiles"
mkdir -p "$profiles"
profile="$profiles/$uuid.mobileprovision"
cp "$work/profile.mobileprovision" "$profile"
security create-keychain -p "$password" "$keychain"
security set-keychain-settings -lut 3600 "$keychain"
security unlock-keychain -p "$password" "$keychain"
# macOS 26 can report a password error when inferring the PKCS#12 format.
if ! security import "$work/cert.p12" -P "$IOS_P12_PASSWORD" -t cert -f pkcs12 \
    -T /usr/bin/codesign -k "$keychain"; then
    if openssl pkcs12 -in "$work/cert.p12" -passin env:IOS_P12_PASSWORD -noout >/dev/null 2>&1; then
        echo "::error::OpenSSL accepted the runner's P12 and password. macOS Keychain could not import the file."
    else
        echo "::error::OpenSSL also failed to read the P12. Check IOS_P12_BASE64, IOS_P12_PASSWORD and the P12 export format."
    fi
    exit 1
fi
unset IOS_P12_BASE64 IOS_P12_PASSWORD IOS_PROFILE_BASE64
security set-key-partition-list -S apple-tool:,apple:,codesign: -s -k "$password" "$keychain" >/dev/null
security list-keychains -d user -s "$keychain"
identity=$(security find-identity -v -p codesigning "$keychain" | awk -F'"' '/Apple Distribution:/{print $2; exit}')
[[ -n "$identity" ]] || { echo "No valid Apple Distribution identity"; exit 1; }

dotnet publish iPad/iPad.csproj -c Release -f net10.0-ios -r ios-arm64 \
  -p:ArchiveOnBuild=true -p:BuildIpa=true "-p:IpaPackagePath=$RUNNER_TEMP/WorshipInc.ipa" \
  "-p:ApplicationDisplayVersion=$VERSION" "-p:ApplicationVersion=$BUILD_NUMBER" \
  "-p:CodesignKey=$identity" "-p:CodesignProvision=$uuid" "-p:CodesignKeychain=$keychain"
test -s "$RUNNER_TEMP/WorshipInc.ipa"
unzip -tq "$RUNNER_TEMP/WorshipInc.ipa"

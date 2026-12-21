#!/bin/sh
# Run on a Mac with a fresh iPad simulator already booted.
set -eu
cd "$(dirname "$0")"
case "$(uname -m)" in
    arm64) rid=iossimulator-arm64 ;;
    x86_64) rid=iossimulator-x64 ;;
    *) echo "Unsupported simulator architecture" >&2; exit 1 ;;
esac

device=$(xcrun simctl list devices booted | sed -nE 's/^ *iPad.*\(([0-9A-Fa-f-]{36})\) \(Booted\).*$/\1/p' | head -n 1)
if [ -z "$device" ]; then
    echo "Boot an iPad in Simulator first." >&2
    exit 1
fi

dotnet build iPad.csproj -c Release -r "$rid"
set -- bin/Release/net10.0-ios/"$rid"/*.app
if [ "$#" -ne 1 ] || [ ! -d "$1" ]; then
    echo "Expected one simulator app bundle." >&2
    exit 1
fi
bundle=$(/usr/libexec/PlistBuddy -c 'Print :CFBundleIdentifier' "$1/Info.plist")
[ "$bundle" = com.worshipinc.next ] || exit 1
if xcrun simctl get_app_container "$device" "$bundle" app >/dev/null 2>&1; then
    echo "Worship Inc is already installed. Use a fresh iPad simulator for this first-launch check." >&2
    exit 1
fi

xcrun simctl install "$device" "$1"
xcrun simctl launch "$device" "$bundle"
data=$(xcrun simctl get_app_container "$device" "$bundle" data)
for attempt in $(seq 1 30); do
    if [ -n "$(find "$data" -path '*/WorshipInc.Next/playlist.json' -size +0c -print)" ]; then
        echo "Worship Inc created the first playlist. Check that the song sheet is visible in Simulator."
        exit 0
    fi
    sleep 1
done
echo "First launch did not create the playlist within 30 seconds. Check Simulator and the device log." >&2
exit 1

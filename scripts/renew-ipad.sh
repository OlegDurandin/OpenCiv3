#!/bin/bash
# Re-sign the existing export with the account configured in Xcode.
set -euo pipefail
cd "$(dirname "$0")/.."
base="$PWD/Exports/iPad"
last="$base/last-install.txt"
install=yes
if [[ "${1:-}" == --build-only ]]; then
    install=no
    shift
fi
if [[ $# == 2 ]]; then
    device=$1
    project=$2
    previous_bundle=""
elif [[ $# == 0 && -f "$last" ]]; then
    { read -r device; read -r project; read -r previous_bundle; } < "$last"
else
    echo "Usage: bash scripts/renew-ipad.sh [--build-only] DEVICE_ID Exports/iPad/project.XXXXXXXX/OpenCiv3.xcodeproj" >&2
    exit 2
fi
if [[ ! -f "$project/project.pbxproj" || -z "$device" ]]; then
    echo "Supply the connected iPad ID and the existing OpenCiv3 Xcode project." >&2
    exit 2
fi

xcodebuild -project "$project" -scheme OpenCiv3 -configuration Debug \
    -destination "platform=iOS,id=$device" -derivedDataPath "$base/build" \
    -allowProvisioningUpdates -quiet build
app="$base/build/Build/Products/Debug-iphoneos/OpenCiv3.app"
codesign --verify --deep --strict "$app"
bundle=$(plutil -extract CFBundleIdentifier raw -o - "$app/Info.plist")
if [[ -n "$previous_bundle" && "$bundle" != "$previous_bundle" ]]; then
    echo "The bundle identifier changed. Restore it in Xcode to retain your saves." >&2
    exit 1
fi
expiry=$(security cms -D -i "$app/embedded.mobileprovision" | plutil -extract ExpirationDate raw -o - -)
echo "Profile expires: $expiry"
if [[ "$install" == no ]]; then
    echo "Verified build only. The iPad is unchanged."
    exit 0
fi
xcrun devicectl device install app --device "$device" "$app" --timeout 180
printf '%s\n' "$device" "$project" "$bundle" > "$last"
echo "Installed. Start OpenCiv3 on the iPad."

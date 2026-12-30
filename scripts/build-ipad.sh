#!/bin/bash
# Export to a fresh directory, keeping prior Xcode projects and signing settings.
set -euo pipefail
cd "$(dirname "$0")/.."
export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}"
export DOTNET_PROCESSOR_COUNT="${DOTNET_PROCESSOR_COUNT:-4}"
export PATH="$DOTNET_ROOT:$PATH"
godot="${GODOT:-$HOME/Applications/Godot_mono_4.4.1.app/Contents/MacOS/Godot}"
base="$PWD/Exports/iPad"
template="$base/tools/ios.zip"
mkdir -p "$base/tools"
if [[ ! -x "$godot" || "$("$godot" --version)" != 4.4.1.stable.mono.* ]]; then
    echo "Set GODOT to the Godot .NET 4.4.1 executable" >&2
    exit 1
fi
if [[ ! -d C7/Assets/Art || ! -d C7/addons/markdownlabel/addons ]]; then
    echo "Initialize the submodules with git submodule update --init --recursive" >&2
    exit 1
fi
if [[ ! -f "$template" ]]; then
    installed="$HOME/Library/Application Support/Godot/export_templates/4.4.1.stable.mono/ios.zip"
    if [[ -f "$installed" ]]; then
        cp "$installed" "$template"
    else
        echo "Extract templates/ios.zip from the Godot 4.4.1 .NET templates to $template" >&2
        exit 1
    fi
fi
echo "d51de5d015b960b6651fc50b0e53937d4a5421fc42f2724f2ded3d113857146c  $template" | shasum -a 256 -c -
out=$(mktemp -d "$base/project.XXXXXXXX")
dotnet build C7/C7.csproj -m:1
"$godot" --headless --path C7 --export-debug iPad "$out/OpenCiv3.ipa"
/usr/bin/python3 scripts/ipad-resources.py "$out"
/usr/bin/python3 scripts/ipad-scene.py "$out"
echo "Xcode project: $out/OpenCiv3.xcodeproj"
xcodebuild -project "$out/OpenCiv3.xcodeproj" -scheme OpenCiv3 -configuration Debug \
    -destination 'generic/platform=iOS' -derivedDataPath "$base/build" \
    CODE_SIGNING_ALLOWED=NO build
app="$base/build/Build/Products/Debug-iphoneos/OpenCiv3.app"
test -f "$app/Lua/civ3/ruleset.json"
# Compare the packaged rules and behaviors with this checkout. A reused
# Xcode build directory can otherwise conceal a stale resource.
diff -qr -x '.*' -x '*.import' -x '*.uid' C7/Lua "$app/Lua"
test -d "$app/Assets/Art"
test -f "$app/Frameworks/C7.framework/C7"
# A validly signed app can still be rejected by UIKit before Godot starts.
scene_key=UIApplicationSceneManifest.UISceneConfigurations.UIWindowSceneSessionRoleApplication.0.UISceneDelegateClassName
test "$(plutil -extract "$scene_key" raw -o - "$app/Info.plist")" = OpenCiv3SceneDelegate
# The managed UI finds the Pencil bridge by name at runtime.
nm -gjU "$app/OpenCiv3" | grep -Fx '_OpenCiv3PencilHover' >/dev/null
nm -gjU "$app/OpenCiv3" | grep -Fx '_OpenCiv3PencilAction' >/dev/null
nm -gjU "$app/OpenCiv3" | grep -Fx '_OpenCiv3Battery' >/dev/null
nm -gjU "$app/OpenCiv3" | grep -Fx '_OpenCiv3ProfileExpiry' >/dev/null
echo "Unsigned build: $app"

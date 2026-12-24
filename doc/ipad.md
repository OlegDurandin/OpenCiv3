# OpenCiv3 on iPad

This experimental build targets a physical iPad in landscape orientation. It starts with the standalone OpenCiv3 art and rules. It does not import a desktop installation, existing saves, or account settings. The in-game encyclopedia uses generated statistics when the original text is unavailable.

## Build on macOS

Use Xcode with the iOS SDK, .NET 8 and the .NET edition of [Godot 4.4.1](https://godotengine.org/download/archive/4.4.1-stable/). Initialize the repository submodules. Install the matching .NET export templates in Godot or extract `templates/ios.zip` from the official .NET template archive to `Exports/iPad/tools/ios.zip`.

From the repository root, run

```sh
git submodule update --init --recursive
export GODOT="$HOME/Applications/Godot_mono_4.4.1.app/Contents/MacOS/Godot"
bash scripts/build-ipad.sh
```

Set `GODOT` to the executable inside your installation. Set `DOTNET_ROOT` if your SDK is outside `~/.dotnet`. Optionally set `APPLE_TEAM_ID` in your shell before building. Keep credentials and provisioning profiles out of Git.

The script exports to a new directory, adds the loose Lua, Assets and Text folders required by System.IO, then checks an unsigned device build. Use the printed Xcode project path. The script also registers a single UIKit scene that hosts Godot’s window and forwards suspend and resume events. A direct Godot 4.4.1 export omits these files and the [scene lifecycle support required by current iPadOS builds](https://developer.apple.com/documentation/technotes/tn3187-migrating-to-the-uikit-scene-based-life-cycle). Godot needs a nonempty team value during export, so the script clears the temporary value or replaces it with your team before Xcode runs.

The Godot 4.4.1 .NET archive tested here contains an x86_64 simulator engine even though the framework directory mentions arm64. An arm64-only simulator cannot run that binary. The physical-device engine is arm64.

## Install on your iPad

1. Open the generated `OpenCiv3.xcodeproj`. In Xcode settings, sign in under **Apple Accounts**.
2. Connect and unlock your iPad, confirm trust if asked and follow Apple's [Developer Mode instructions](https://developer.apple.com/documentation/xcode/enabling-developer-mode-on-a-device).
3. Select the **OpenCiv3** target, then **Signing & Capabilities**. Enable automatic signing and select your **Personal Team**. If the bundle identifier is unavailable, choose your own unique identifier. Keep it the same for subsequent installs.
4. Choose the iPad as the run destination and press **⌘R**. For a [free personal team](https://developer.apple.com/help/account/basics/about-your-developer-account), repeat the install from the same project after the seven-day provisioning profile expires. Keep the existing app installed to preserve local saves.

## Map controls

Tap to select or to confirm the destination of a move order. Double-tap a friendly city to open it. Drag to pan and pinch to zoom. Hold for half a second and release to open the context menu or inspect a tile. A drag or pinch cancels the tap.

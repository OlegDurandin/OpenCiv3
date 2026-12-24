"""Install single-window UIKit scene support into a Godot 4.4.1 iOS export."""
import plistlib
import re
import shutil
import sys
from pathlib import Path

project = Path(sys.argv[1]).resolve()
pbx = project / "OpenCiv3.xcodeproj/project.pbxproj"
info = project / "OpenCiv3/OpenCiv3-Info.plist"
settings = plistlib.loads(info.read_bytes())
delegate = "OpenCiv3SceneDelegate"
config = {
    "UISceneConfigurationName": "OpenCiv3",
    "UISceneClassName": "UIWindowScene",
    "UISceneDelegateClassName": delegate,
}
manifest = {
    "UIApplicationSupportsMultipleScenes": False,
    "UISceneConfigurations": {"UIWindowSceneSessionRoleApplication": [config]},
}
if settings.get("UIApplicationSceneManifest", manifest) != manifest:
    sys.exit("This export already defines a different UIKit scene configuration.")

# Use the same group and build phase as the template's native C++ source.
def source_entry(match):
    line = match.group()
    entry = line.replace("dummy.cpp", delegate + ".m").replace("sourcecode.cpp.cpp", "sourcecode.c.objc")
    return line + "\n" + re.sub(r"\b[0-9A-F]{24}\b", lambda m: "C7AD" + m[0][4:], entry)

text = pbx.read_text()
if delegate + ".m" not in text:
    text, count = re.subn(r"^.*?/\* dummy\.cpp(?: in Sources)? \*/.*$", source_entry, text, flags=re.MULTILINE)
    if count != 4:
        sys.exit("Cannot identify the Godot source group and build phase.")
    pbx.write_text(text)
shutil.copyfile(Path(__file__).with_name(delegate + ".m"), project / "OpenCiv3" / (delegate + ".m"))
settings["UIApplicationSceneManifest"] = manifest
# Make the local Saves and Civ3 folders accessible through Files and Finder.
settings["UIFileSharingEnabled"] = True
settings["LSSupportsOpeningDocumentsInPlace"] = True
# The template emits empty purpose strings for features the game doesn't use.
for key in ("NSCameraUsageDescription", "NSMicrophoneUsageDescription", "NSPhotoLibraryUsageDescription"):
    if settings.get(key) == "":
        del settings[key]
info.write_bytes(plistlib.dumps(settings))

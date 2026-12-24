"""Add the loose files used by System.IO to Godot's generated Xcode project."""
from pathlib import Path
import os
import plistlib
import re
import shutil
import sys

project = Path(sys.argv[1]).resolve()
source = Path(__file__).resolve().parents[1]
pbx = project / "OpenCiv3.xcodeproj/project.pbxproj"
text = pbx.read_text()
team = os.environ.get("APPLE_TEAM_ID", "")
if team and not re.fullmatch(r"[A-Z0-9]{10}", team):
    sys.exit("APPLE_TEAM_ID must be a ten-character Apple team ID")
# Godot requires a nonempty export value even for simulator builds.
text = text.replace("LOCALBUILD", team or '""')

# Duplicate the four resource references for the PCK, retaining their groups
# and build phases. Xcode folder references keep all subdirectories intact.
def folder_entry(match):
    line = match.group()
    entries = [line]
    for index, name in enumerate(("Assets", "Lua", "Text")):
        new_line = line.replace("OpenCiv3.pck", name).replace("lastKnownFileType = file;", "lastKnownFileType = folder;")
        entries.append(re.sub(r"\b[0-9A-F]{24}\b", lambda m: f"C70{index}" + m[0][4:], new_line))
    return "\n".join(entries)

text, count = re.subn(r"^.*?/\* OpenCiv3\.pck(?: in Resources)? \*/.*$", folder_entry, text, flags=re.MULTILINE)
if count != 4 or text.count("lastKnownFileType = folder;") < 3:
    sys.exit("Unexpected Xcode project format. Check the Godot version.")
for name in ("Lua", "Assets"):
    shutil.copytree(source / "C7" / name, project / name,
                    ignore=shutil.ignore_patterns(".*", "*.import", "*.uid"))
(project / "Text").mkdir()
for name in ("credits.txt", "asset_credits.md"):
    path = source / "C7/Text" / name
    if path.exists():
        shutil.copy(path, project / "Text")
shutil.copy(source / "NOTICE.md", project / "Text")

# Godot 4.4 adds MetalFX even to simulator builds. Only the device SDK
# ships it. Keep weak linking there, and omit it on the simulator.
text = "\n".join(line for line in text.splitlines() if "MetalFX.framework" not in line) + "\n"
text = text.replace('OTHER_LDFLAGS = ', '"OTHER_LDFLAGS[sdk=iphoneos*]" = "$(inherited) -weak_framework MetalFX";\n\t\t\t\tOTHER_LDFLAGS = ')
pbx.write_text(text)

# The exporter reads the desktop orientation before feature overrides apply.
info = project / "OpenCiv3/OpenCiv3-Info.plist"
settings = plistlib.loads(info.read_bytes())
settings["UISupportedInterfaceOrientations~ipad"] = [
    "UIInterfaceOrientationLandscapeRight", "UIInterfaceOrientationLandscapeLeft"]
info.write_bytes(plistlib.dumps(settings))

#!/usr/bin/env python3
"""Transfer a local Civilization III Complete installation to a personal iPad."""
import argparse
from pathlib import Path
import shutil
import subprocess
import tempfile


def stage(source, target):
    rules = source / "Conquests/conquests.biq"
    for required in (rules, source / "Art/buttonsFINAL.pcx", source / "Art/Terrain/xtgc.pcx",
                     source / "Conquests/Text/PediaIcons.txt", source / "Conquests/Text/Civilopedia.txt"):
        if not required.is_file() or required.is_symlink():
            raise SystemExit(f"Missing file in Civilization III Complete: {required}")

    count = size = 0
    for expansion in ("", "CIV3PTW", "Conquests"):
        for folder in ("Art", "Text", "Sounds"):
            root = source / expansion / folder
            if not root.is_dir() or root.is_symlink() or root.parent.is_symlink():
                raise SystemExit(f"Expected a local media directory: {root}")
            for path in root.rglob("*"):
                if path.is_symlink() or not path.is_file() or path.name.startswith("."):
                    continue
                dest = target / expansion / folder / path.relative_to(root)
                dest.parent.mkdir(parents=True, exist_ok=True)
                shutil.copy2(path, dest)
                size += path.stat().st_size
                count += 1
    print(f"Prepared {count} media files ({size / 1024**2:.0f} MiB)", flush=True)
    return rules


def transfer_scenarios(install, staging, copy):
    # Keep the relative layout used by the BIQ scenario search paths.
    allowed = {".biq", ".pcx", ".flc", ".amb", ".wav", ".txt", ".ini", ".png", ".mp3"}
    for folder in ("Conquests", "Scenarios"):
        root = install / "Conquests" / folder
        if not root.is_dir() or root.is_symlink() or root.parent.is_symlink():
            raise SystemExit(f"Expected a local scenario directory: {root}")
        target = staging / folder
        for path in root.rglob("*"):
            if (path.is_symlink() or not path.is_file() or path.name.startswith(".")
                    or path.suffix.lower() not in allowed):
                continue
            dest = target / path.relative_to(root)
            dest.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(path, dest)
        if target.is_dir():
            subprocess.run(copy + ["--source", str(target), "--destination",
                                   f"Documents/Civ3/Conquests/{folder}"], check=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("install", type=Path, help="directory containing Art, CIV3PTW and Conquests")
    parser.add_argument("--device", required=True, help="iPad identifier from xcrun devicectl list devices")
    parser.add_argument("--bundle", default="org.openciv3.ipad")
    parser.add_argument("--scenarios-only", action="store_true",
                        help="copy Conquests and Scenarios into an existing media installation")
    args = parser.parse_args()
    copy = ["xcrun", "devicectl", "device", "copy", "to", "--device", args.device,
            "--domain-type", "appDataContainer", "--domain-identifier", args.bundle]
    with tempfile.TemporaryDirectory(prefix="openciv3-media-") as tmp:
        if args.scenarios_only:
            transfer_scenarios(args.install, Path(tmp), copy)
            return
        media = Path(tmp) / "Civ3"
        rules = stage(args.install, media)
        subprocess.run(copy + ["--source", str(media), "--destination", "Documents/Civ3"], check=True)
        # A first import becomes selectable only after the media copy succeeded.
        subprocess.run(copy + ["--source", str(rules), "--destination",
                               "Documents/Civ3/Conquests/conquests.biq"], check=True)


if __name__ == "__main__":
    main()

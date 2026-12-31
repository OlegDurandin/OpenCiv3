#!/usr/bin/env bash
# Run from an imported Godot .NET project with a Debug build. Keep all
# settings, saves and logs outside the working tree and the Civ3 install.
# With --finish, pass turns until the player's victory or game-over dialog
# and check it against the Hall of Fame entry in the temporary project.
# With --touch-orders 8, exercise the iPad order bar on the loaded map.
set -euo pipefail
cd "$(dirname "$0")/.."
: "${CIV3_HOME:?Set CIV3_HOME to the Civilization III installation directory}"
godot=${GODOT:-godot}
mac_mono="$HOME/Applications/Godot_mono_4.4.1.app/Contents/MacOS/Godot"
if [[ -z ${GODOT:-} && -x "$mac_mono" ]]; then
    godot="$mac_mono"
fi
if ! version=$("$godot" --version) || [[ "$version" != *mono* ]]; then
    echo "Set GODOT to the Godot .NET executable. This project uses C#." >&2
    exit 1
fi
root=$(cd "$CIV3_HOME" && pwd)
if [[ ! -d "$root/Conquests/Conquests" || ! -f C7/.godot/mono/temp/bin/Debug/C7.dll ]]; then
    echo "Requires Conquests and a Debug build of C7." >&2
    exit 1
fi
out=$(mktemp -d "${TMPDIR:-/tmp}/conquests-ui.XXXXXXXX")
echo "Godot campaign logs in $out"
mkdir "$out/Saves"
for file in "$PWD"/C7/* "$PWD"/C7/.godot; do
    case "${file##*/}" in
        *.ini|Saves|log*|HallOfFame.json|project.godot) continue ;;
    esac
    ln -s "$file" "$out/"
done
sed 's@^config/name=.*@config/name="OpenCiv3ScenarioTest"@' C7/project.godot > "$out/project.godot"
cp scripts/conquests-ui.gd "$out/run.gd"
cat > "$out/C7.ini" <<EOF
[locations]
useStandaloneMode = false
civ3InstallDir = $root
SaveFolder = $out/Saves
[Audio]
MusicVolume = 0
MasterVolume = 0
[Preferences]
AutosaveTurns = 0
DisorderWarnings = false
AnimateBattles = false
AnimateMoves = false
AnimateFriends = false
AnimateEnemies = false
EOF
marker=SCENARIO_FIRST_TURN
if [[ ${1:-} == --finish ]]; then
    shift
    marker=SCENARIO_FINISHED
elif [[ ${1:-} == --touch-orders ]]; then
    shift
    marker=TOUCH_ORDERS_OK
fi
if [[ $# -eq 0 ]]; then set -- 1 2 3 4 5 6 7 8 9; fi
failed=0
for n in "$@"; do
    [[ $n =~ ^[1-9]$ ]] || { echo "Expected a number from 1 to 9" >&2; exit 2; }
    files=("$root/Conquests/Conquests/$n "*.[bB][iI][qQ])
    log="$out/$n.txt"
    if [[ ${#files[@]} == 1 && -f ${files[0]} ]] &&
        "$godot" --headless --path "$out" --log-file "$out/$n.log" \
            --script run.gd -- "${files[0]}" "$marker" > "$log" 2>&1 &&
        grep -q "^$marker" "$log" && ! grep -Eq 'SCRIPT ERROR|Exception:' "$log"; then
        echo "Conquest $n passed"
    else
        echo "Conquest $n failed, see $log" >&2
        failed=1
    fi
    if [[ -f "$out/HallOfFame.json" ]]; then mv "$out/HallOfFame.json" "$out/$n-result.json"; fi
done
exit "$failed"

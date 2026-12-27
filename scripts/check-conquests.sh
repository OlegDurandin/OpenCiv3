#!/usr/bin/env bash
# Run the installed campaigns in independent processes. No game assets are copied.
set -euo pipefail
cd "$(dirname "$0")/.."
: "${CIV3_HOME:?Set CIV3_HOME to the Civilization III installation directory}"
if [[ ! -d "$CIV3_HOME/Conquests/Conquests" || -n "${CI:-}" ]]; then
    echo "Requires a local Conquests installation with CI unset." >&2
    exit 1
fi
out=$(mktemp -d "${TMPDIR:-/tmp}/conquests.XXXXXXXX")
echo "Campaign logs in $out"
dotnet build EngineTests -c Release --nologo -v:q
test_campaign() {
    dotnet test EngineTests -c Release --no-build --filter "FullyQualifiedName~ConquestsCampaignTest.$1"
}
unset OC3_CAMPAIGN OC3_CAMPAIGN_LOG
test_campaign '' # Run the short mechanics checks first.
if [[ $# -eq 0 ]]; then set -- 1 2 3 4 5 6 7 8 9; fi
failed=0
for n in "$@"; do
    [[ $n =~ ^[1-9]$ ]] || { echo "Expected a number from 1 to 9" >&2; exit 2; }
    echo "Conquest $n"
    if OC3_CAMPAIGN=$n OC3_CAMPAIGN_LOG="$out/$n.tsv" test_campaign PlayToVictory \
        && awk -F '\t' 'END {exit !(NR > 2 && $10 && $11)}' "$out/$n.tsv"; then
        tail -1 "$out/$n.tsv" | cut -f1,10,11
    else
        echo "Campaign $n did not finish successfully" >&2
        failed=1
    fi
done
exit "$failed"

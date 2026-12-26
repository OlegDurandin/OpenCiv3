#!/usr/bin/env bash
# Compare committed rules only. Pass origin/... refs to check a fetched pair.
set -eu
cd "$(git rev-parse --show-toplevel)"
desktop=${1:-feature/shared-game-rules}
ipad=${2:-feature/ipad}
left=$(git rev-parse --verify "${desktop}^{commit}")
right=$(git rev-parse --verify "${ipad}^{commit}")

# Lua also supplies gameplay hooks and standalone rule overrides. Leave
# rendering, sound, input and platform-specific tests outside this check.
git diff --exit-code --name-status "$left" "$right" -- \
    C7Engine QueryCiv3 Blast ConvertCiv3Media \
    C7/Lua/civ3/ruleset.json C7/Lua/civ3/behaviors.lua C7/Lua/civ3/behaviors \
    C7/Lua/standalone/ruleset.lua C7/Lua/standalone/utils.lua
printf 'Shared engine and rules match (%s and %s).\n' "$desktop" "$ipad"

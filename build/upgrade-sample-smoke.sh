#!/usr/bin/env bash
# Upgrade sample smoke test (issue #430; CI job "template (demo)", `just upgrade-sample` locally): is the game that was
# brought to 2.0 (Examples/UpgradeSample/v2) still the one of 1.x? Builds it and runs it with `mfe upgrade verify` against
# the baseline that 1.x recorded (Examples/UpgradeSample/v1/upgrade/baseline): watched values per tick and events. Then it
# records a baseline of its own into <work-dir>/baseline and reproduces it, pictures too, since both runs are on this machine.
# v1 is not built: its nodes are gone. It stays as the source to compare v2 with.
#
# usage: build/upgrade-sample-smoke.sh <work-dir>
# env:   CONFIGURATION (Release), BUILD_ARGS (extra dotnet build arguments)
set -euo pipefail

work="${1:?usage: build/upgrade-sample-smoke.sh <work-dir>}"
repo="$(cd "$(dirname "$0")/.." && pwd)"
config="${CONFIGURATION:-Release}"
samples="$repo/Examples/UpgradeSample"

# shellcheck disable=SC2086 # BUILD_ARGS is a list of arguments
dotnet build "$samples/v2/UpgradeSample.Desktop" -c Release -warnaserror ${BUILD_ARGS:-}
# shellcheck disable=SC2086
dotnet build "$repo/Tools/MainframeEngine.Cli" -c "$config" ${BUILD_ARGS:-}

rm -rf "$work/baseline"
mfe=(dotnet run --project "$repo/Tools/MainframeEngine.Cli" -c "$config" --no-build -- upgrade)
"${mfe[@]}" verify --project "$samples/v2" --baseline "$samples/v1/upgrade/baseline" --no-build
"${mfe[@]}" baseline --project "$samples/v2" --baseline "$work/baseline" --no-build
"${mfe[@]}" baseline --check --project "$samples/v2" --baseline "$work/baseline" --no-build
echo "upgrade-sample-smoke: the 2.0 sample does what the 1.x one recorded, and reproduces itself"

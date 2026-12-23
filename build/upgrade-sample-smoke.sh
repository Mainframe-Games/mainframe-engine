#!/usr/bin/env bash
# Upgrade sample smoke test (issue #430; CI job "template (demo)", `just upgrade-sample` locally): builds
# Examples/UpgradeSample/v1, records its baseline with `mfe upgrade baseline` into <work-dir>/baseline, then runs it again
# and compares (`--check`): watched values per tick, events and pictures must reproduce on this machine. The committed
# baseline (upgrade/baseline, recorded on one developer machine) is not touched; `mfe upgrade baseline --check --project
# Examples/UpgradeSample/v1` compares against it.
#
# usage: build/upgrade-sample-smoke.sh <work-dir>
# env:   CONFIGURATION (Release), BUILD_ARGS (extra dotnet build arguments)
set -euo pipefail

work="${1:?usage: build/upgrade-sample-smoke.sh <work-dir>}"
repo="$(cd "$(dirname "$0")/.." && pwd)"
config="${CONFIGURATION:-Release}"
sample="$repo/Examples/UpgradeSample/v1"

# shellcheck disable=SC2086 # BUILD_ARGS is a list of arguments
dotnet build "$sample/UpgradeSample.Desktop" -c Release -warnaserror ${BUILD_ARGS:-}
# shellcheck disable=SC2086
dotnet build "$repo/Tools/MainframeEngine.Cli" -c "$config" ${BUILD_ARGS:-}

rm -rf "$work/baseline"
mfe=(dotnet run --project "$repo/Tools/MainframeEngine.Cli" -c "$config" --no-build -- upgrade baseline --project "$sample" --baseline "$work/baseline" --no-build)
"${mfe[@]}"
"${mfe[@]}" --check
echo "upgrade-sample-smoke: the sample's baseline was recorded and reproduced"

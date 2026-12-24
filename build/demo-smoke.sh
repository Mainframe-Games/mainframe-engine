#!/usr/bin/env bash
# Demo smoke test (CI job "template"; run it locally the same way): builds Examples/Demo, runs its tests, then its scenarios
# (`mfe test`, docs/tools/scenario-tests.md): every scene, without errors, within its counters and with the picture of its golden.
# <work-dir>/test has the results, a folder for each scenario, and new-goldens/ with the pictures that are not the golden's.
#
# usage: build/demo-smoke.sh <work-dir> [mfe test arguments]   CI passes --require-goldens
# env:   CONFIGURATION (Release), BUILD_ARGS (extra dotnet build arguments)
set -euo pipefail

work="${1:?usage: build/demo-smoke.sh <work-dir> [mfe test arguments]}"
shift
repo="$(cd "$(dirname "$0")/.." && pwd)"
config="${CONFIGURATION:-Release}"

# The projects, not Demo.slnx: a solution build leaves projects outside it (the engine) in Debug.
for project in Examples/Demo/Demo.Desktop Examples/Demo/Demo.Tests Tools/MainframeEngine.Cli; do
  # shellcheck disable=SC2086 # BUILD_ARGS is a list of arguments
  dotnet build "$repo/$project" -c "$config" -warnaserror ${BUILD_ARGS:-}
done
dotnet test "$repo/Examples/Demo/Demo.Tests" -c "$config" --no-build

dotnet "$repo/Tools/MainframeEngine.Cli/bin/$config/net11.0/mfe.dll" test --project "$repo/Examples/Demo" \
  --configuration "$config" --no-build --out "$work/test" "$@"

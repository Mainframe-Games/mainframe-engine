#!/bin/sh
# Copies the lavapipe frames a CI run recorded without a golden into Tests/MainframeEngine.RenderTests/Goldens/lavapipe/,
# for review: `just goldens-from-ci <run-id>`. CI's render-tests job uploads one render-tests-<shard> artifact per shard;
# a frame with no golden is in its artifacts/render-tests/new-goldens/lavapipe/ (docs/tools/testing.md#recording-goldens).
# The Demo's scenarios are in the artifact of the job `template (demo)`: their pictures without a golden, or that differ from it, go to
# Examples/Demo/Tests/Scenarios/Goldens/lavapipe/ (docs/tools/scenario-tests.md#goldens).
# Needs gh, signed in. Run ids: `gh run list --workflow ci.yml --branch <branch>`.
set -eu

[ $# -eq 1 ] || { echo "usage: $0 <ci-run-id>" >&2; exit 2; }
run=$1
root=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
goldens="$root/Tests/MainframeEngine.RenderTests/Goldens/lavapipe"
command -v gh >/dev/null || { echo "gh not found (https://cli.github.com)" >&2; exit 1; }

download=$(mktemp -d)
trap 'rm -rf "$download"' EXIT
gh run download "$run" --repo Mainframe-Games/mainframe-engine -p 'render-tests-*' -p template-and-demo-smoke-demo -D "$download"

demo="$download/template-and-demo-smoke-demo"
scenarios=$([ ! -d "$demo" ] || find "$demo" -path '*/new-goldens/lavapipe/*.png' -type f | sort)
found=$(find "$download" -path "$demo" -prune -o -path '*/new-goldens/lavapipe/*.png' -type f -print | sort)
if [ -z "$found$scenarios" ]; then
  echo "Run $run recorded no lavapipe frame without a golden: nothing to copy."
  exit 0
fi

added=0 replaced=0
for png in $found; do
  name=$(basename "$png")
  if [ -e "$goldens/$name" ]; then replaced=$((replaced + 1)); state=replaced; else added=$((added + 1)); state=new; fi
  cp "$png" "$goldens/$name"
  echo "  $state  Goldens/lavapipe/$name"
done
for png in $scenarios; do
  name=${png#*/new-goldens/}
  golden="$root/Examples/Demo/Tests/Scenarios/Goldens/$name"
  if [ -e "$golden" ]; then replaced=$((replaced + 1)); state=replaced; else added=$((added + 1)); state=new; fi
  mkdir -p "$(dirname "$golden")"
  cp "$png" "$golden"
  echo "  $state  Examples/Demo/Tests/Scenarios/Goldens/$name"
done
echo "$added new, $replaced replaced. Look at each next to its moltenvk golden before committing (testing.md#recording-goldens)."

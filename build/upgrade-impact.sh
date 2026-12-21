#!/usr/bin/env bash
# The "Upgrade impact" check (docs/upgrade/2.0/README.md#the-upgrade-impact-check, issue #428): a pull request that
# changes what a game is built against must say what a game has to do about it.
#
# It fails only when all three hold:
#   1. the change touches the public API baseline (MainframeEngine/CompatibilitySuppressions.xml, which package
#      validation makes a breaking change edit) or a file format's fixtures (Tests/Assets/Formats/, which
#      FileFormatFixtureTests makes a version bump add to);
#   2. the pull request's "## Upgrade impact" section is missing or empty (HTML comments do not count; "None" does); and
#   3. nothing under docs/upgrade/ changed.
# Every other pull request passes, whatever its description says: docs-only pull requests can never fail it.
#
# usage: git diff --name-only --no-renames HEAD^1 HEAD | PR_BODY="$body" build/upgrade-impact.sh
#        build/upgrade-impact.sh --self-test
set -euo pipefail

# The text of the "## Upgrade impact" section without HTML comments and blank space; empty when there is none.
impact_text() {
  printf '%s\n' "$1" | tr -d '\r' | awk '
    /^## / { inside = ($0 ~ /^## Upgrade impact[ \t]*$/); next }
    inside { print }
  ' | perl -0pe 's/<!--.*?-->//gs; s/\s+//g'
}

check() { # $1: changed paths, one per line; $2: the pull request description
  local triggers guide
  triggers="$(printf '%s\n' "$1" | grep -E '^(MainframeEngine/CompatibilitySuppressions\.xml$|Tests/Assets/Formats/)' || true)"
  if [ -z "$triggers" ]; then
    echo "upgrade-impact: no public API baseline or file format change; nothing to check."
    return 0
  fi
  guide="$(printf '%s\n' "$1" | grep -E '^docs/upgrade/' || true)"
  if [ -n "$guide" ]; then
    echo "upgrade-impact: ok, the upgrade guide changed with it:"
    printf '  %s\n' $guide
    return 0
  fi
  if [ -n "$(impact_text "$2")" ]; then
    echo "upgrade-impact: ok, the pull request's Upgrade impact section is filled in."
    return 0
  fi
  echo "upgrade-impact: this pull request changes what games are built against:"
  printf '  %s\n' $triggers
  echo "Say what a game has to change: add an entry under docs/upgrade/ (docs/upgrade/2.0/README.md#entry-format), or"
  echo "fill in the pull request's '## Upgrade impact' section ('None' when a game changes nothing), then re-run this job."
  return 1
}

self_test() {
  local failed=0 api='MainframeEngine/CompatibilitySuppressions.xml' format='Tests/Assets/Formats/scene/v3.mfscene'
  expect() { # $1: pass|fail, $2: name, $3: paths, $4: body
    local result=pass
    check "$3" "$4" > /dev/null || result=fail
    if [ "$result" = "$1" ]; then echo "ok   $2"; else echo "FAIL $2: expected $1, got $result"; failed=1; fi
  }
  expect pass 'docs-only change, no description' $'docs/proposals/ecs.md\nmemory/decisions/0316-upgrade-path-to-2-0.md' ''
  expect pass 'code change that touches neither trigger' 'MainframeEngine/Src/Core/Engine.cs' ''
  expect fail 'API baseline, no section' "$api" $'## What changed\nRemoved Foo.'
  expect fail 'API baseline, section holds only the template comment' "$api" $'## Upgrade impact\n\n<!--\nWrite "None".\n-->\n\n## State changes\nNone'
  expect fail 'format fixture, empty section' "$format" $'## Upgrade impact\r\n\r\n## State changes\r\nNone\r\n'
  expect pass 'API baseline, section says None' "$api" $'## Upgrade impact\n\nNone\n\n## State changes\nNone'
  expect pass 'format fixture, section names the entry' "$format" $'## Upgrade impact\nScenes are format 3: docs/upgrade/2.0/files.md.\n'
  expect pass 'API baseline, guide changed, no section' "$api"$'\ndocs/upgrade/2.0/patterns.md' ''
  expect fail 'API baseline, text only under another heading' "$api" $'## Not done\nNone\n\n## Upgrade impact\n'
  return $failed
}

if [ "${1:-}" = "--self-test" ]; then
  self_test
  exit $?
fi

check "$(cat)" "${PR_BODY:-}"

#!/usr/bin/env bash
# Fails when a project, script, recipe, workflow or source file still names a path that moved to another repository
# (ADR 0289: the Forest and Neon to mainframe-engine-showcase; the editor, the video library and their tests to
# mainframe-editor; Studio's helper, Native/PluginHost, comes back). Docs and memory may mention them as history; check.sh checks their links. CI runs this in the
# workflow job. The engine still names the editor's test assembly (InternalsVisibleTo), which is not a path.
set -euo pipefail
cd "$(dirname "$0")/.."
moved='Examples/(Forest|Neon)([^A-Za-z0-9_]|$)|MainframeEngine\.(Editor|Video)(\.Tests)?([/\\]|\.csproj)|package-editor\.sh|editor-icons/'
if git grep -nIE "$moved" -- . ':!docs' ':!memory' ':!*.md' ':!build/check-moved-paths.sh'; then
  echo "error: the lines above name paths that moved out of this repository (ADR 0289)" >&2
  exit 1
fi
echo "check-moved-paths: ok"

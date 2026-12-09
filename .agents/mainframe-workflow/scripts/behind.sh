#!/usr/bin/env bash
# Print one line when a newer workflow release exists than the one vendored
# next to this script, and nothing otherwise. Always exits 0: check.sh turns the
# line into a warning, and the projects' SessionStart hook hands it to the agent.
# The repo is public, so private projects' CI can read its tags. No network or
# an empty MAINFRAME_WORKFLOW_REMOTE skips it. Bash 3.2 safe.
set -u

vendor=$(cd "$(dirname "$0")/.." && pwd -P)
remote=${MAINFRAME_WORKFLOW_REMOTE-https://github.com/Mainframe-Games/workflow.git}
semver_re='^[0-9]+\.[0-9]+\.[0-9]+$'

current=
[ -f "$vendor/VERSION" ] && current=$(tr -d '\r \n' < "$vendor/VERSION")
[ -n "$remote" ] && [[ $current =~ $semver_re ]] || exit 0

newest() {
  sort -t. -k1,1n -k2,2n -k3,3n | tail -n 1
}

latest=$(git -c http.lowSpeedLimit=1 -c http.lowSpeedTime=10 \
  ls-remote --tags --refs "$remote" 'v*' 2>/dev/null |
  sed -n 's#.*refs/tags/v##p' | grep -E "$semver_re" | newest)
if [ -n "$latest" ] && [ "$latest" != "$current" ] &&
  [ "$(printf '%s\n%s\n' "$current" "$latest" | newest)" = "$latest" ]; then
  echo "workflow $current is behind v$latest; follow .agents/mainframe-workflow/workflow/update.md (mf-update) before other work"
fi
exit 0

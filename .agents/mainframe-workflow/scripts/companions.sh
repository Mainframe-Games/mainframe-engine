#!/usr/bin/env bash
# Check that the companion plugins of workflow/README.md#companion-skills are
# installed and enabled in Claude Code. With --install, add the missing
# marketplaces, install the missing plugins and enable disabled ones.
# User scope on purpose: companions follow the person, not the project.
# Bash 3.2 safe: macOS still ships it.
set -euo pipefail

usage() {
  echo "usage: companions.sh [--install]" >&2
  exit 2
}

die() {
  echo "companions: $*" >&2
  exit 1
}

install=false
case "${1-}" in
  "") ;;
  --install) install=true ;;
  *) usage ;;
esac
[ $# -le 1 ] || usage

# <plugin>@<marketplace> <marketplace's GitHub repo>. Keep in step with the
# Companion skills table in workflow/README.md.
companions='superpowers@claude-plugins-official anthropics/claude-plugins-official
mattpocock-skills@claude-plugins-official anthropics/claude-plugins-official
ponytail@ponytail DietrichGebert/ponytail'

command -v claude >/dev/null 2>&1 ||
  die "need claude (Claude Code). With another agent, install the companions in workflow/README.md by hand, or skip them"

# "<id> <enabled>" per installed plugin, from the pretty-printed JSON.
plugin_states() {
  claude plugin list --json | awk '
    /"id":/ { id = $2; gsub(/[",]/, "", id) }
    /"enabled":/ { on = $2; gsub(/,/, "", on); print id, on }'
}

marketplaces() {
  claude plugin marketplace list --json | awk '/"name":/ { n = $2; gsub(/[",]/, "", n); print n }'
}

states=$(plugin_states)
known=$(marketplaces)
missing=0

while read -r id repo; do
  state=$(printf '%s\n' "$states" | awk -v id="$id" '$1 == id { print $2 }')
  case "$state" in
    true)
      echo "ok        $id"
      continue
      ;;
    false) echo "disabled  $id" ;;
    *) echo "missing   $id" ;;
  esac
  missing=$((missing + 1))
  $install || continue

  if [ "$state" = false ]; then
    claude plugin enable "$id"
    continue
  fi
  market=${id#*@}
  if ! printf '%s\n' "$known" | grep -qxF "$market"; then
    claude plugin marketplace add "$repo"
    known="$known
$market"
  fi
  claude plugin install "$id"
done <<< "$companions"

if [ "$missing" -eq 0 ]; then
  echo "all companions installed"
elif $install; then
  echo "installed $missing; restart Claude Code sessions to load them"
else
  echo "$missing missing or disabled: run with --install" >&2
  exit 1
fi

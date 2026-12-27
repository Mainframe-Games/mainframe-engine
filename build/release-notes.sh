#!/usr/bin/env bash
# Prints a release's notes: GitHub's generated notes with "What's Changed" grouped under headers by each PR title's
# "Area:" prefix (Shaders/Vulkan → Rendering, Demo/Forest/Neon → Examples, ...; no known prefix → Other), headers in a
# fixed order, each bullet "* <title> by @<user> (#<n>)". A title without a known prefix goes by its words.
# build/release-notes/<tag>.md, when there is one, is printed above the list. New Contributors and Full Changelog are kept as generated.
#   build/release-notes.sh <tag> [target-commitish] [previous-tag]
# The tag need not exist yet. Without a previous tag GitHub picks the latest release. Repository: $GITHUB_REPOSITORY,
# else the checkout's. Requires gh (authenticated). See docs/export/release.md#release-notes.
set -euo pipefail

tag="${1:?usage: build/release-notes.sh <tag> [target-commitish] [previous-tag]}"
target="${2:-}"
previous="${3:-}"
repo="${GITHUB_REPOSITORY:-$(gh repo view --json nameWithOwner -q .nameWithOwner)}"

args=(-f "tag_name=${tag}")
[[ -n "$target" ]] && args+=(-f "target_commitish=${target}")
[[ -n "$previous" ]] && args+=(-f "previous_tag_name=${previous}")
body="$(gh api "repos/${repo}/releases/generate-notes" "${args[@]}" -q .body)"

# GitHub lists the pull requests that were merged into the target. Those of a branch that was rebased onto it are only in
# their commits' titles, which end with "(#<n>)": add the ones it left out. A commit that joins several pull requests has
# their titles as paragraphs of its message, and those count instead of its own. A pull request that only brings such a
# branch over says "do not squash" in its title, and is no change of its own.
body="$(sed '/^\* .*do not squash).* in https:/d' <<<"$body")"
since="$previous"
[[ -z "$since" && "$body" =~ /compare/([^ ]+)\.\.\. ]] && since="${BASH_REMATCH[1]}"
if [[ -n "$since" ]]; then
  head="${target:-$tag}" page=1 missing=""
  while :; do
    commits="$(gh api "repos/${repo}/compare/${since}...${head}?per_page=100&page=${page}" \
      -q '.commits[] | (.author.login // .commit.author.name | gsub(" "; "-")) + " " +
        (.commit.message | [split("\n\n")[1:][] | split("\n")[0] | select(test("^[^*-].* \\(#[0-9]+\\)$"))] as $joined
          | if ($joined | length) > 1 then $joined[] else split("\n")[0] end)')"
    [[ -n "$commits" ]] || break
    while IFS= read -r commit; do
      if [[ "$commit" =~ ^([^ ]+)\ (.*)\ \(#([0-9]+)\)$ ]]; then
        author="${BASH_REMATCH[1]}" subject="${BASH_REMATCH[2]}" pull="${BASH_REMATCH[3]}"
        if ! grep -Eq "/pull/${pull}\$" <<<"$body"; then
          missing="* ${subject} by @${author} in https://github.com/${repo}/pull/${pull}"$'\n'"${missing}"
        fi
      fi
    done <<<"$commits"
    page=$((page + 1))
  done
  if [[ -n "$missing" ]]; then
    [[ "$body" == *"## What's Changed"* ]] || body="## What's Changed"$'\n'"$body"
    body="${body/"## What's Changed"/"## What's Changed"$'\n'"${missing%$'\n'}"}"
  fi
fi

# Header order; then each PR title prefix (lower case) → its header.
headers=("ECS" "Rendering" "Physics" "Audio" "Navigation" "UI" "Core" "Upgrading" "Editor" "Examples" "Build & Tooling" "Docs" "Other")
declare -A category=(
  [rendering]=Rendering [shaders]=Rendering [vulkan]=Rendering [post]=Rendering [particles]=Rendering
  [text]=Rendering [gizmos]=Rendering [sky]=Rendering [shadows]=Rendering [water]=Rendering [trees]=Rendering
  [physics]=Physics [ragdoll]=Physics [joints]=Physics
  [audio]=Audio [music]=Audio [zzfx]=Audio
  [navigation]=Navigation
  [ui]=UI [rmlui]=UI [settings]=UI
  [core]=Core [engine]=Core [content]=Core [scene]=Core [nodes]=Core [math]=Core [animation]=Core [paths]=Core
  [resources]=Core [serialization]=Core [saves]=Core [networking]=Core [steamworks]=Core [steam]=Core
  [localization]=Core [l10n]=Core [recording]=Core [profiler]=Core [input]=Core [project]=Core [gamehost]=Core
  ["gameplay toolkit"]=Core
  [editor]=Editor ["project manager"]=Editor [video]=Editor ["video mode"]=Editor [inspector]=Editor
  [demo]=Examples [forest]=Examples [neon]=Examples [examples]=Examples [beach]=Examples
  [build]=Build\ \&\ Tooling [release]=Build\ \&\ Tooling [ci]=Build\ \&\ Tooling [tests]=Build\ \&\ Tooling
  [tools]=Build\ \&\ Tooling [workflow]=Build\ \&\ Tooling [template]=Build\ \&\ Tooling [templates]=Build\ \&\ Tooling
  [natives]=Build\ \&\ Tooling [nuget]=Build\ \&\ Tooling [export]=Build\ \&\ Tooling ["linux install.sh"]=Build\ \&\ Tooling
  [docs]=Docs ["docs site"]=Docs [readme]=Docs
  [ecs]=ECS ["edit mode"]=Editor ["in-game editor"]=Editor ["render world"]=Rendering
)

# A title without a known prefix: the first pattern its lower-case text matches says the header.
keywords=(
  "upgrade|nodes of 1.x|old file names=Upgrading"
  "^docs|agents.md=Docs"
  "tests |mfe |replay|debug link|game template|tools|agent guide=Build & Tooling"
  "studio|sound|audio|voices|reverb|headphone=Audio"
  "jolt|physics|joint|ragdoll|contact|bodies=Physics"
  "navigation|ground in tiles|paths=Navigation"
  "ui |ui$|labels=UI"
  "demo=Examples"
  "gpu|render|mesh|light|drawn|views|streaming|terrain|rivers|trees|particles|sprites|canvas=Rendering"
  "entit|nodes|systems|node tree|world|scenes=ECS"
  "network|replicated|animation|walkers|clips|ik |spine|reload|jobs|job workers=Core"
)
header_of() { # <title>
  local lower="${1,,}" entry prefix
  if [[ "$1" == *": "* ]]; then
    prefix="${lower%%: *}"
    if [[ -n "${category[$prefix]:-}" ]]; then
      echo "${category[$prefix]}"
      return
    fi
  fi
  for entry in "${keywords[@]}"; do
    if [[ "$lower" =~ ${entry%=*} ]]; then
      echo "${entry##*=}"
      return
    fi
  done
  echo Other
}
declare -A grouped=()

bullet='^\* (.*) by @([^ ]+) in https://[^ ]+/pull/([0-9]+)$'
emit_groups() {
  local header first=1
  for header in "${headers[@]}"; do
    [[ -n "${grouped[$header]:-}" ]] || continue
    ((first)) || echo
    first=0
    printf '### %s\n%s' "$header" "${grouped[$header]}"
  done
  grouped=()
}

# A release with something to explain has a summary of its own, above the list.
summary="$(dirname "$0")/release-notes/${tag}.md"
if [[ -f "$summary" ]]; then
  cat "$summary"
  echo
fi

in_changes=0
while IFS= read -r line; do
  if [[ "$line" == "## What's Changed" ]]; then
    in_changes=1
    echo "$line"
    echo
    continue
  fi
  if ((in_changes)) && [[ "$line" == "## "* || "$line" == "**Full Changelog**"* ]]; then
    in_changes=0
    emit_groups
    echo
    echo
  fi
  if ((in_changes)); then
    if [[ "$line" =~ $bullet ]]; then
      title="${BASH_REMATCH[1]}" user="${BASH_REMATCH[2]}" number="${BASH_REMATCH[3]}"
      title="${title#'[2.0] '}" # the pull requests of the 2.0 branch
      header="$(header_of "$title")"
      grouped[$header]+="* ${title} by @${user} (#${number})"$'\n'
    fi
    continue
  fi
  echo "$line"
done <<<"$body"
((in_changes)) && emit_groups
exit 0

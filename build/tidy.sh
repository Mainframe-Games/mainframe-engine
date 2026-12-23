#!/usr/bin/env bash
# Removes the local worktrees and branches whose pull request has merged into main or a release line (2.0).
#
#   build/tidy.sh [--dry-run] [branch...]
#
# With branches named, only those are considered: a thread names its own right after its PR merges. With none, it sweeps
# every branch and also leaves worktrees used in the last 24 hours, since their thread may still be going.
#
# A branch counts as merged only when its tip is exactly the commit a merged PR ended on, so a branch with later commits
# stays. A worktree stays when it has uncommitted or untracked files, or a process is running in it. Ignored files
# (build output, artifacts/) go with a removed worktree: copy out what you want first. Branches on GitHub are untouched.
set -euo pipefail

dry_run=
[ "${1:-}" = --dry-run ] && { dry_run=1; shift; }

# Reading status must not touch a worktree's index: its time is how the sweep sees recent use.
export GIT_OPTIONAL_LOCKS=0

merged=$(gh pr list --state merged --limit 1000 --json headRefOid,baseRefName \
  --jq '.[] | select(.baseRefName | test("^(main|[0-9]+\\.[0-9]+)$")) | .headRefOid')
cwds=$(lsof -d cwd -Fn 2>/dev/null | sed -n 's/^n//p' || true)
[ -n "$cwds" ] || { echo "tidy: lsof shows no running processes, so worktrees in use cannot be told apart" >&2; exit 1; }
main_checkout=$(git worktree list --porcelain | sed -n '1s/^worktree //p')

is_merged() { grep -qxF "$1" <<<"$merged"; }
keep() { echo "keep    $1: $2"; }

# Removes the worktree $2 of $1 (a branch, or a detached worktree's path), or says why it stays and fails.
remove_worktree() {
  local name=$1 dir=$2 git_dir changes
  [ "$dir" != "$main_checkout" ] || { keep "$name" "checked out in the main checkout"; return 1; }
  if awk -v d="$dir" '$0 == d || index($0, d "/") == 1 { found = 1 } END { exit !found }' <<<"$cwds"; then
    keep "$name" "a process is running in $dir"; return 1
  fi
  changes=$(git -C "$dir" status --porcelain) || { keep "$name" "cannot read $dir"; return 1; }
  [ -z "$changes" ] || { keep "$name" "uncommitted or untracked files in $dir"; return 1; }
  git_dir=$(git -C "$dir" rev-parse --absolute-git-dir)
  if [ -n "$sweep" ] && [ -n "$(find "$git_dir/index" "$git_dir/logs/HEAD" -mmin -1440 2>/dev/null)" ]; then
    keep "$name" "$dir was used in the last 24 hours (name the branch to remove it now)"; return 1
  fi
  echo "remove  worktree $dir"
  # --force because git refuses any worktree with submodules (Plugins/Spine); the checks above stand in for its own.
  [ -n "$dry_run" ] || git worktree remove --force "$dir" || { keep "$name" "git could not remove $dir"; return 1; }
}

tidy_branch() {
  local branch=$1 tip dir
  tip=$(git rev-parse --verify --quiet "refs/heads/$branch") || { keep "$branch" "no such local branch"; return 0; }
  is_merged "$tip" || { keep "$branch" "no merged PR ends on its last commit"; return 0; }
  dir=$(git for-each-ref --format='%(worktreepath)' "refs/heads/$branch")
  [ -z "$dir" ] || remove_worktree "$branch" "$dir" || return 0
  echo "remove  branch $branch (${tip:0:8})"
  # The old value makes git refuse if the branch moved since it was checked.
  [ -n "$dry_run" ] || git update-ref -d "refs/heads/$branch" "$tip"
}

if [ $# -gt 0 ]; then
  sweep=
  for branch in "$@"; do tidy_branch "$branch"; done
else
  sweep=1
  while read -r branch; do
    [ "$branch" = main ] || tidy_branch "$branch"
  done < <(git for-each-ref --format='%(refname:lstrip=2)' refs/heads)
  # Detached worktrees belong to no branch.
  while IFS=$'\t' read -r head dir; do
    if is_merged "$head"; then remove_worktree "$dir" "$dir" || true; else keep "$dir" "detached, not a merged PR's commit"; fi
  done < <(git worktree list --porcelain | awk '/^worktree /{d=substr($0,10)} /^HEAD /{h=$2} /^detached/{print h "\t" d}')
fi

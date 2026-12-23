#!/usr/bin/env bash
# Checks build/tidy.sh on a throwaway repo with a fake `gh`: run it after changing the script.
set -euo pipefail

tidy=$(cd "$(dirname "$0")" && pwd)/tidy.sh
tmp=$(cd "$(mktemp -d)" && pwd -P)
trap 'kill "${sleeper:-}" 2>/dev/null || true; rm -rf "$tmp"' EXIT
mkdir "$tmp/bin" "$tmp/wt"
git init -q -b main "$tmp/repo"
cd "$tmp/repo"
git config user.name test
git config user.email test@example.com
echo ignored > .gitignore
git add . && git commit -qm base

for b in finished dirty untracked busy recent ahead unmerged; do
  git worktree add -q -b "$b" "$tmp/wt/$b" main
  git -C "$tmp/wt/$b" commit -q --allow-empty -m "$b"
done
git branch fresh main
git branch plain finished
git worktree add -q --detach "$tmp/wt/detached" finished

{ echo '#!/bin/sh'; echo 'cat <<X'; for b in finished dirty untracked busy recent ahead; do git rev-parse "$b"; done; echo X; } > "$tmp/bin/gh"
chmod +x "$tmp/bin/gh"
export PATH="$tmp/bin:$PATH"

echo x >> "$tmp/wt/dirty/.gitignore"
echo x > "$tmp/wt/untracked/new"
echo x > "$tmp/wt/finished/ignored"
git -C "$tmp/wt/ahead" commit -q --allow-empty -m more
for b in finished dirty untracked busy ahead unmerged detached; do
  touch -t 202001010000 "$tmp/repo/.git/worktrees/$b/index" "$tmp/repo/.git/worktrees/$b/logs/HEAD"
done
(cd "$tmp/wt/busy" && exec sleep 60) &
sleeper=$!
sleep 0.5

expect() { [ "$2" = "$3" ] || { echo "FAIL $1: expected '$2', got '$3'" >&2; exit 1; }; }
worktrees() { ls "$tmp/wt" | paste -sd' ' -; }
branches() { git branch --format='%(refname:short)' | paste -sd' ' -; }

before=$(worktrees)
bash "$tidy" --dry-run > "$tmp/dry"
expect "dry run removes nothing" "$before" "$(worktrees)"
bash "$tidy" > "$tmp/run"
expect "dry run lists what a run does" "$(cat "$tmp/dry")" "$(cat "$tmp/run")"
expect "worktrees after a sweep" "ahead busy dirty recent unmerged untracked" "$(worktrees)"
expect "branches after a sweep" "ahead busy dirty fresh main recent unmerged untracked" "$(branches)"
bash "$tidy" recent busy dirty > /dev/null
expect "worktrees after naming branches" "ahead busy dirty unmerged untracked" "$(worktrees)"
echo "tidy: ok"

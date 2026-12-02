# Ship

1. Run the gates from `.agents/workflow.md`.
2. Close the proposal, if there is one, as the Shipping section says:
   - `move`: its content moves to the current-state doc, with a "Changes from the proposal" section. Repoint links to it.
   - `status`: the doc stays, and gets a status and a dated build log.
3. Write a log from `.agents/mainframe-workflow/templates/log.md`. Write none if nothing changed.
4. Put status changes in the log's `## State changes`, not in the state file or the milestones. See [State sync](state-sync.md). Tick a milestone only when it works for a player, not when it compiles.
5. Run `.agents/mainframe-workflow/scripts/check.sh`.
6. Commit and push as the project's Commits and Git sections say.
7. Open the PR.
8. Once it merges, check its branch is gone from the remote. If it is not, delete it and turn on automatic deletion with `gh repo edit --delete-branch-on-merge`.
9. Then clean up locally, before the session ends. Confirm the PR shows merged first (`gh pr view <number> --json state`). Run these from the main checkout, not from the worktree:
   1. If the work ran in a worktree: `git worktree remove <path>`. If git refuses because the worktree has uncommitted or untracked files, stop and report them. Never use `--force`.
   2. `git branch -D <branch>`. It needs `-D`: after a squash merge, git sees the branch as unmerged.
   3. `git switch <default branch>`, then `git pull --ff-only --prune`. If the switch fails on local changes, stop and report.

## PR body

- **What changed**
- **For review**: where a reviewer should look hardest.
- **Verification**: what ran, and what it showed.
- **Not done**: what was left out or not verified.
- **Human checks**: what a person must check.

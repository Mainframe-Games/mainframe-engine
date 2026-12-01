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

## PR body

- **What changed**
- **For review**: where a reviewer should look hardest.
- **Verification**: what ran, and what it showed.
- **Not done**: what was left out or not verified.
- **Human checks**: what a person must check.

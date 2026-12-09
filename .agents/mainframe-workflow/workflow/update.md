# Update

Bring this project's copy of the workflow to the newest release, in a branch and PR of its own, without touching the
work in progress. Do it whenever the workflow is behind: the project's SessionStart hook says so when a session
starts, and the check warns. It is pre-approved: commit, push and
open the PR without asking.

## Steps

1. Take the newest version from the check's warning (`workflow X is behind vY`).
2. Clone that tag outside the project:

   ```bash
   wf=$(mktemp -d)/workflow
   git clone -q --depth 1 --branch vY https://github.com/Mainframe-Games/workflow.git "$wf"
   ```

3. From the project root, run `bash "$wf/scripts/update.sh"`. It syncs in a temporary worktree off the default
   branch, commits, pushes `workflow-vY` and opens a PR. The current checkout, branch and uncommitted files stay as
   they are. It skips a project whose update branch is already pushed.
4. If the PR lists new keys for `.agents/workflow.md`, tell the owner: they are off while blank, and turning one on is
   a change of its own.
5. Give the owner the PR link, then carry on with the work.

## Done when

- The update PR is open, or `update.sh` reported the project as skipped.

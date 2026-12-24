---
decisions: memory/decisions
decision_naming: numbered
proposals: docs/proposals
plans: memory/plans
state: memory/context/current-state.md
milestones: docs/milestones.md
state_max_lines: 100
layout:
lfs:
engine:
---

# Project workflow

This project's settings for the [workflow](https://github.com/Mainframe-Games/workflow/blob/main/workflow/README.md). They win over the workflow pages.

In the block above, paths are relative to the repo root and a blank value means unused. `decision_naming` is `numbered`, `dated` or `slug`. `layout`, `lfs` and `engine` are blank here: this repo is the engine itself, not a game project, and it commits binaries (natives, `.spv`, goldens) outside LFS.

## Gates

Commands that must pass before shipping. Rendering changes need a GPU and a display; on macOS keep the display awake.

- `just build`
- `dotnet build MainframeEngine.slnx -c Release -warnaserror -p:CompileShaders=false`
- `just test`
- `just test-render`
- `just format-check`
- `just shaders-check`
- `just workflow-check`

## Shipping

`move`

When a proposal in `docs/proposals/` ships, move its content into the current-state doc in its engine area's folder (`docs/<area>/`, listed in the area's `README.md`), add a "Changes from the proposal" section, repoint links, and put the tick of its `docs/milestones.md` row in the PR description's State changes ([State sync](#state-sync)).

Update the `docs/<area>/` doc for any subsystem a change touches, the structure map in `docs/engine/architecture-overview.md` when code is added or moves, and `AGENTS.md` when a rule or a way to verify changes. `docs-site/` is generated from `docs/`.

`memory/context/progress-log.md` is history. Work writes no log: the per-work logs that were in `memory/logs/` are in the git history.

## State sync

The workflow's [state sync](https://github.com/Mainframe-Games/workflow/blob/main/workflow/state-sync.md) covers `docs/milestones.md` and
`memory/context/current-state.md` (ADR 0280 is why). `just state-pending` runs `check.sh --pending`, and `check.sh`
fails a feature branch that edits either file. Here:

- Run a sync before a release too: the docs site publishes `docs/milestones.md`.
- The state file is one fact per line, hard-wrapped at 120 characters.

## Commits

Commit and push only when the owner asks. Subjects are plain: `Area: outcome`, and the PR number lands with the merge.

## Git

- `main` is PR-only and `ci-success` must pass. Squash merges only, no force pushes.
- Branches are `feature/<slug>` or `fix/<slug>`.
- When your PR has merged, remove its worktree and local branch: run `just tidy <branch>` from outside that worktree.
  `just tidy` sweeps all merged ones and leaves anything uncommitted, running or used in the last 24 hours.
- Releases come from `publish.yml`. Never bump versions in files.
- GitHub Actions minutes are scarce: run things locally first, using Docker for Linux.

## Human checks

- Inspect the PNGs of any golden changed by `just golden-update` before committing.
- Rumble, gamepads, audio feel and visual quality on real hardware.
- Benchmarks count only on the machine that recorded `baseline.json`, when it is quiet.

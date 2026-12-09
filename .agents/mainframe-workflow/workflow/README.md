# Workflow

How work gets done in a Mainframe project. Read `.agents/workflow.md` first: it holds this project's paths, gates and shipping rules, and it wins over these pages.

## Size

| Size | What it is | Path |
|---|---|---|
| Small | A fix, or one or two files | Branch, gates, PR |
| Medium | More than a couple of files | Plan, then build |
| Large | A new system, or behaviour other work relies on | Propose, plan, build |

A project begins with [New project](new-project.md). Every piece of work begins with [Start](start.md) and ends with [Ship](ship.md). [Propose](propose.md) and [Plan](plan.md) follow from the size. [Decide](decide.md), [Engine bug](engine-bug.md) and [Memory](memory.md) apply when needed. [State sync](state-sync.md) runs when the owner asks, and before a release. [Setup](setup.md) readies a machine, and [Update](update.md) runs whenever the workflow is behind.

## Layout

Every game project has the same folders. `layout: standard` in `.agents/workflow.md` makes the check enforce them.

| Folder | What it holds |
|---|---|
| `art/` | Source files of external art tools: Blender, Krita, Spine, Affinity, audio projects |
| `docs/` | Everything worth keeping, in version control: design and specs (`design/`), decisions (`decisions/`), plans, logs, notes and the inbox ([Memory](memory.md)), milestones, current state |
| `game/` | The game project |
| `builds/` | Exported builds. Gitignored |
| `tools/` | Tools agents or people write to help build the game |

Hard rules:

- Every binary file goes through Git LFS. `lfs: required` makes the check fail on a binary added or changed outside it.
- A project on Mainframe Engine uses the `MainframeEngine` NuGet package: no engine submodule, no project reference to an engine checkout. `engine: mainframe` makes the check enforce it. Projects on another engine leave it blank.
- An engine bug or feature a project needs is an issue in the project and one in the engine repo, each linking to the other ([Engine bug](engine-bug.md)).
- `docs/` is one Obsidian vault, and the only place project knowledge lives: no agent memory in the home directory.


## Companion skills

Agent plugins bring skills of their own. Use them inside these steps, never in place of them. Where a companion
overlaps a page here, the page wins: it decides what gets made and where it is saved, and the companion only shapes
how the step is done. Where a companion's rule conflicts with the ground rules below, the ground rules win. Names
differ between hosts and plugins, so match a skill by what it does. If one is not installed, say so once and skip it: [Setup](setup.md) checks
and installs them.

| Step | Companion | Use it for |
|---|---|---|
| [Start](start.md) | `grill-me` (mattpocock-skills) | The [questions](start.md#questions): one at a time, each with a recommended answer |
| [Start](start.md), [Propose](propose.md) | superpowers `brainstorming` | Exploring approaches. Start's playback and the owner's confirmation replace its design doc and approval; a design goes in the proposal |
| [Plan](plan.md) | superpowers `writing-plans` | Breaking work into small verifiable steps, written in the plan file [Plan](plan.md) names |
| Build | ponytail | The smallest change that does the whole job |
| Build | superpowers `test-driven-development` | A failing test before the code |
| Build | superpowers `systematic-debugging` | Any bug or failing test, before a fix |
| Build | superpowers `subagent-driven-development`, `using-git-worktrees` | Independent plan steps, and work kept off the default branch |
| [Ship](ship.md) | superpowers `requesting-code-review` | A review of the diff before the PR |
| [Ship](ship.md) | superpowers `verification-before-completion` | Running the gates and reading their output before saying it works |

[Ship](ship.md) replaces superpowers' `finishing-a-development-branch`: never merge locally, and push only as Ship
says. Output-style plugins, such as terse replies or ADHD formatting, are personal: install them in your own agent
settings, not in a project.

## Ground rules

**People**

- The owner decides. Question them at the start of every piece of work ([Start](start.md#questions)). After that, ask only when the answer changes what gets built.
- People own feel and visual judgement. Build it, expose the knobs, and list what a person must check.
- Verify from the command line before asking a person.

**Honesty**

- A gate must be able to fail. If a tool exits 0 regardless, gate on what it prints.
- Say what was not verified.
- After five failed attempts at the same problem, stop and report.
- Record dead ends.

**Git**

- The default branch changes only through a PR. No direct pushes, and no bypass for anyone.
- Its history stays linear: every PR is squash-merged. No merge commits, no rebase merges.
- A PR's branch is deleted when it merges.
- GitHub enforces these three in every repo, so nobody has to remember. A project's config cannot relax them. Set them up with `scripts/protect.sh` from the [workflow repo](https://github.com/Mainframe-Games/workflow#add-it-to-a-project).
- Commit and push only when the owner asks. A workflow [Update](update.md) is the one exception: it commits, pushes and opens its own PR.
- Never bump versions by hand, deploy, or touch anything live unless asked.

**Documents**

- Project instructions live in `AGENTS.md`. Any agent-specific instruction file only points to it.
- Code wins over docs about what exists. List conflicts rather than silently resolving them.
- Link rather than restate. Pages in `docs/` link with Obsidian `[[wikilinks]]`: `[[page]]`, `[[page|text]]`, `[[page#Heading]]`, `![[picture.png]]`. The docs site and the check resolve them the way Obsidian does.
- Do not record what code or git already shows.
- Never record secrets.
- Add a file rather than edit a shared one. An index is generated, never hand-kept.
- Feature work never edits the state file or the milestones. Its status changes go in its log, and a [state sync](state-sync.md) applies them.
- Never delete a plan, log or decision.

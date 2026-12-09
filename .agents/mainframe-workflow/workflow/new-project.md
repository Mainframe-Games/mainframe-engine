# New project

Every Mainframe project starts with the same [layout](README.md#layout): the workflow, `AGENTS.md`, `art/`, `docs/` rendered as a site by `just docs`, `game/`, `builds/` and `tools/`, with Git LFS for every binary and `docs/` as an Obsidian vault. Do this before the first feature, and in any existing repo that has no `.agents/workflow.md`.

You need a checkout of the [workflow repo](https://github.com/Mainframe-Games/workflow) at its newest tag. Below, `$WF` is its path. Run every command from the project's root.

## Steps

1. Branch: `git switch -c feature/new-project`.
2. Install the workflow: `bash $WF/scripts/sync.sh .`
3. Copy the scaffold. `-n` keeps every file the project already has:

   ```bash
   cp -Rn .agents/mainframe-workflow/templates/new-project/. .
   ```

4. Add the docs recipes, the ignores and the LFS types. This creates any file that is missing:

   ```bash
   cat .agents/mainframe-workflow/templates/docs.just >> justfile
   cat .agents/mainframe-workflow/templates/gitignore >> .gitignore
   cat .agents/mainframe-workflow/templates/gitattributes >> .gitattributes
   git lfs install
   ```

   A project that already has `.claude/settings.json` adds by hand what the scaffold's copy holds: `"autoMemoryEnabled": false`
   ([Memory](memory.md)) and the SessionStart hook that runs `behind.sh` ([Update](update.md)).
   An existing project moves its binaries into LFS with `git lfs migrate import --no-rewrite` on the paths the check
   names, and its art into `art/`. Add any binary type the project uses that the list lacks.

5. Replace the block at the top of `.agents/workflow.md` with this layout, the one every Mainframe project uses:

   ```yaml
   decisions: docs/decisions
   decision_naming: dated
   proposals: docs/design
   plans: docs/plans
   logs: docs/logs
   state: docs/state.md
   milestones: docs/milestones.md
   state_max_lines: 100
   layout: standard
   lfs: required
   engine: mainframe
   ```

   A game on another engine leaves `engine` blank. Then fill in the rest of the file: gates, shipping, commits, git and
   human checks.
6. Put `@AGENTS.md` in `CLAUDE.md`, and nothing else. Project instructions go in `AGENTS.md`: what the project is, how to build and run it, and its rules.
7. Replace every `TODO` the scaffold left: `grep -rn TODO docs docs-site/astro.config.mjs`. The site's name is `title` in `docs-site/astro.config.mjs`. An existing project moves its docs into `docs/`, its agent memory into `docs/notes/` ([Memory](memory.md)), and states its facts in the state file.
8. Build the site: `just docs-build`. The first run creates `docs-site/package-lock.json`. Commit it.
9. Run `bash .agents/mainframe-workflow/scripts/check.sh`. The install branch may create the state file and the milestones; later branches may not.
10. Run [Setup](setup.md) if this machine has not: it installs the companion skills.
11. [Ship](ship.md) it. Then protect the repo and add the check to CI, as the [workflow repo's README](https://github.com/Mainframe-Games/workflow#add-it-to-a-project) says.

## Done when

- `.agents/workflow.md` has the layout above and no `TODO`.
- `CLAUDE.md` holds only `@AGENTS.md`.
- `just docs` serves the site, and every page in `docs/` is in its sidebar.
- `just docs-build` and `check.sh` both pass.

## The docs site

`docs-site/` is [Astro Starlight](https://starlight.astro.build/). It renders `docs/` and adds nothing GitHub would not show, so the Markdown stays the source of truth.

- Each page's title is its `# H1`. No frontmatter.
- The sidebar lists each top-level page, and each folder of pages as a group. A new page or folder needs no config change.
- Relative links keep working on GitHub and on the site. A link out of `docs/` goes to the file on GitHub. A broken link fails `just docs-build`.
- ` ```mermaid ` blocks render as diagrams.
- `docs/images/favicon.ico`, `.svg` or `.png` becomes the favicon.

The site is the project's own once copied: change it freely. A project with a landing page or a deploy adds them itself, as `mainframe-engine` does.

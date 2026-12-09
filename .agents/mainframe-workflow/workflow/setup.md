# Setup

Get a machine ready for the workflow: the [companion skills](README.md#companion-skills) installed and enabled for
the person running the agent. Run it once per machine, after a workflow update adds a companion, and whenever one is
missing.

## Steps

1. Run `bash .agents/mainframe-workflow/scripts/companions.sh` (in the workflow repo: `scripts/companions.sh`). It
   lists each companion as ok, missing or disabled, and changes nothing.
2. If all are ok, go to step 5.
3. Show the owner what is missing and ask before installing. Plugins install for the user, so they load in every
   project.
4. On a yes, run it again with `--install`. It adds missing marketplaces, installs missing plugins and enables
   disabled ones.
5. Copy the `mf-new-project` skill into `~/.claude/skills/`, replacing any older copy, so agents offer the workflow
   in a Mainframe repo that has none: `cp -R .claude/skills/mf-new-project ~/.claude/skills/` (in the workflow repo:
   `skills/mf-new-project`). It always clones the newest release, so the copy never goes stale.
6. Tell the owner to restart their agent sessions: new plugins and skills load at session start.
7. Run the check again. It must print `all companions installed`.

The script needs Claude Code. With another agent it stops: install that agent's equivalents of the companions by
hand, or skip them. The workflow works without them.

## Done when

- The check prints `all companions installed`, or the owner chose to skip what is missing.
- `~/.claude/skills/mf-new-project/SKILL.md` exists.

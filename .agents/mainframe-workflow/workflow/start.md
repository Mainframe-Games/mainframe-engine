# Start

Do this before changing anything. Skip a step when `.agents/workflow.md` leaves its path blank.

1. Read `.agents/workflow.md`. If it is missing, the project is not set up: follow [New project](new-project.md) first.
2. Read the state file and the milestones, then run `.agents/mainframe-workflow/scripts/check.sh --pending`: status changes merged since the last [state sync](state-sync.md). They are true, though the two files do not show them yet. If it warns that the workflow is behind, follow [Update](update.md), then carry on.
3. Read the two or three newest logs, and the plans they reference. If the project has `docs/notes/`, scan their `summary` lines and read the ones that touch the work ([Memory](memory.md)).
4. Read the proposal or design doc for the area. Implement from it; do not re-derive it.
5. Check the branch, and whether the checkout is behind its remote. A stale checkout gives wrong answers.
6. Report in a few lines: where things stand, what comes next, and any conflict between docs and code.
7. Question the owner about the work, as [below](#questions). Do this for every piece of work, unasked.
8. Choose a size from the [table](README.md#size) and follow its path.

## Questions

The owner should not have to think of everything up front. Question them until the work is clear, before any code.

- Look first. Never ask what the code, docs or logs already answer.
- Ask one question at a time. Give your recommended answer and why, and offer choices where you can.
- Cover what is still unclear of:
  - the outcome, and who it is for: a player, a developer, the owner;
  - what is in scope, and what is out;
  - Done when: what a reader can check yes or no;
  - constraints: platforms, performance, dependencies, the engine;
  - edge cases and failure: empty, too many, offline, a bad save;
  - how it is verified, and what a person must check.
- Scale to the work. A small fix may need one or two questions. Large work goes on until the scenarios could be written.
- Stop when you could write Done when without guessing. Then play back the goal, scope, what is out and Done when in a few lines, and wait for the owner to confirm.
- If the owner says to go ahead without questions, stop asking. List your assumptions, and repeat them in the PR's Not done.

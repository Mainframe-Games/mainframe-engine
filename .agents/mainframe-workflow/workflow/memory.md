# Memory

What an agent learns that a later session needs goes in the project's `docs/`, never in a memory folder under the home
directory. The repo carries it to every machine and every agent, and review sees it. Claude Code's own auto memory
writes to the home directory, so the project turns it off in `.claude/settings.json` (`"autoMemoryEnabled": false`).

## Where it goes

- A fact about the game, a system or a decision: the design page or decision it belongs to.
- A quick capture, to sort later: `docs/inbox/YYYY-MM-DD-slug.md`.
- Anything else a later session must know: a gotcha, the owner's feedback on how to work, a pointer to an outside
  resource: `docs/notes/slug.md`, one topic per page.

## A note

```markdown
---
type: gotcha
summary: One line a reader scans to decide whether to open it.
---

# Title

The fact. For feedback, why it was given and how to apply it.
Related: [[other-note]], [[physics]] (a design page).
```

`type` is `gotcha`, `feedback`, `reference` or `project`. The slug is lower case with hyphens.

## Rules

- Look first. Update the page that already covers it rather than adding a second.
- A note that grows into how a system works moves to its design page. Repoint links to it.
- Link liberally with `[[wikilinks]]`.
- Delete a note that turns out wrong. Sort the inbox into notes or design pages, then delete what was sorted.
- Never record secrets, or what the code or git already show.
- Read the notes that touch the work at the start of it ([Start](start.md)).

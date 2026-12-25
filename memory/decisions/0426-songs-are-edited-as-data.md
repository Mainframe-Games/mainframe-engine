# ADR 0426 — Agents edit songs as a list of edits

- **Date:** 2026-12-25
- **Status:** accepted
- **Docs:** docs/audio/studio-cli.md

## Context

Agents write songs in the `.mfsong` files, and people in the view. An agent that rewrites the JSON by hand has to count ticks, can leave a file that does not load, and can lose what the view keeps. The proposal left open whether edits need a short note syntax of their own.

## Decision

- **`mfe music edit` takes a JSON list of edits**, made through `SongDocument`: clamped, with undo, and written like a save. The list is made completely or not at all, and an unknown property is an error.
- **Notes are short, the rest is plain JSON.** `["C#4", "1:2", "1/8", 90]` in place of a syntax to learn and to parse. Ticks and MIDI numbers work everywhere too, and `describe` writes notes that `setNotes` takes as they are.
- **The parts live in the Studio library**, not in the tool, for the view and the debug link.
- **`check` measures what can be measured:** peaks, loudness by BS.1770, silence, the seam of a loop, missing files. Clipping is a warning, since a song's level is a choice until it is heard.
- **A bake is stale when a bake would give something else.** It is planned again and compared by its input hashes, not by the files' dates, which a git checkout changes.
- **The options `--render-song` and `--bake-song`** of the old editor are gone; `mfe music render` and `bake` do that.

## Ruled out

- **A text notation** such as ABC: it has no place for clips, layers or synth parameters, so agents would need both.
- **Telling agents to edit the file:** it works, and stays possible, but nothing checks the result.

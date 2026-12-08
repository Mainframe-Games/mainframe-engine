---
summary: >-
  ADR 0291: the editor's Game mode is frozen; Music and Video become their own apps (Mainframe Music, Mainframe
  Video); Game mode is deleted after they ship, then the engine drops editor-only code. Proposal accepted, Phase 1 done.
---

# 2026-12-08: Editor phase-out, Phase 1

Branch `feature/editor-phase-out`. No plan (Phase 1 is docs and a decision). Proposal:
[Editor phase-out](../../docs/design/future/editor-phase-out.md), accepted by the owner.

## What changed

- `docs/design/future/editor-phase-out.md`: the proposal, five phases: freeze Game mode, Mainframe Music, Mainframe
  Video, delete Game mode, engine cleanup (the editor link becomes a tools link; edit mode, Simulate, `[EditorIcon]`,
  code reload and possibly object-ID picking leave the engine). Phase 1 ticked.
- `memory/decisions/0291-editor-game-mode-frozen.md`: the decision. ADR 0289's Status points to it.
- `docs/design/making-games-without-the-editor.md`: each Game-mode task mapped to the template, the VS Code extension,
  `mfe`, `mf-export`, the dev overlay; what has no replacement yet (terrain, tile, sprite, tree painting).
- In `mainframe-editor` (its own PR): a frozen notice in `README.md` and the freeze rule in `AGENTS.md`.

## Decisions

- [ADR 0291](../decisions/0291-editor-game-mode-frozen.md). The owner no longer uses Game mode, wants to keep Music
  (as a DAW) and Video (as a video editor) as their own apps on the engine, and wants games exported with the engine
  alone. `mf-export` already references only `MainframeEngine`.
- The engine cleanup waits for Game mode's deletion: the frozen editor still builds against that code.

## Dead ends

None.

## Verified

- `check.sh`: ok.
- `just docs-build`: builds, with the two new pages under `/docs/design/` and `/docs/proposals/`. It warns about an
  empty `i18n` collection and a missing `404` entry, neither from these pages.

## Not verified

- The build and test gates were not run: the change is Markdown only.
- Whether the two docs-build warnings predate this branch.

## State changes

- `memory/context/current-state.md` "Editor" line: add that Game mode is frozen (ADR 0291); Music and Video move to
  their own apps (Mainframe Music, Mainframe Video), then the editor is archived
  (`docs/design/future/editor-phase-out.md`).
- `memory/context/current-state.md` Next steps: priority 7 (macOS code signing for the editor build) is dropped with the
  freeze; code signing returns for the Music and Video apps.
- `docs/milestones.md` M10 row "After M10: remote scene tree, simulate mode, box selection, multi-node gizmo, docking":
  ⬜ → ⏭ skipped (ADR 0291).

## Next

- Phase 2: Mainframe Music (new repo, its own shell, Music code and `mfplughost` moved with history). First answer the
  proposal's open question on app names.

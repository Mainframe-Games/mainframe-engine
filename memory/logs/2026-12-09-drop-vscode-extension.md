---
summary: >-
  The VS Code extension is gone (repo deleted, Marketplace listing removed); the docs for making games without the
  editor point at Mainframe Harness, `just`/`dotnet run --scene` and any .NET debugger instead.
---

# 2026-12-09: Drop the VS Code extension

Branch `feature/drop-vscode-extension-docs`. No plan (docs only).

## What changed

- `docs/design/making-games-without-the-editor.md`: the extension rows become Mainframe Harness (day to day), Play
  (`just` recipe or `dotnet run -- --scene`) and Debug (any .NET debugger); the day's loop drops the Engine preview;
  "Not covered yet" adds live scene/`.rml` preview.
- `docs/design/future/editor-phase-out.md`: the harness replaces the extension in Problem, Goals, Non-goals and the
  "instead of Game mode" table.
- Outside this repo, by the owner: `Mainframe-Games/mainframe-engine-vscode-extension` deleted,
  `mainframe-games.mainframe-engine-extension` removed from the Marketplace.

## Decisions

- Mainframe Harness replaces the extension as the day-to-day tool (owner, 2026-12-09). It has no engine or scene
  preview; running the game with `--scene` stands in for it.

## Dead ends

- None.

## Verified

- `check.sh`. No code changed, so the build, test and render gates were not run.
- `gh repo view` on the extension repo: not found. The Marketplace item page: 404.

## Not verified

- The generated docs-site pages.

## State changes

- None.

## Next

- None.

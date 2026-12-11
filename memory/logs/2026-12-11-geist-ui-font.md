---
summary: >-
  Geist (OFL, v1.10.0) is the engine's default UI font (widgets, loading, markers, Label3D, CLI contact sheet, Demo,
  docs site); Lato stays bundled as LatoLatin. ADR 0294. Seven goldens per driver and the Demo screenshots re-recorded.
---

# 2026-12-11: Geist as the default UI font

Branch `feature/geist-ui-font`. Plan: [Geist as the default UI font](../plans/2026-12-11-geist-ui-font.md).

## What changed

- `MainframeEngine/Assets/UI/fonts/`: `Geist-Regular.ttf`, `Geist-Bold.ttf`, `Geist-Italic.ttf` (the upstream v1.10.0
  release's static TTFs) and `OFL-Geist.txt`. `UiServer` loads them with the rest of the folder (`font-family: Geist`).
- Geist is the default: `widgets.rcss`, `loading.rcss`, `markers.rcss`, `Label3D.DefaultFontPath`, the `mfe anim render`
  contact sheet, the Demo's `terminal.rml` and `MusicVisualizer2D`, the docs site (`sync-docs.mjs`, `theme.css`,
  Mermaid in `Head.astro`).
- Lato Latin stays bundled and loaded (`font-family: LatoLatin`); tests that use it as a fixture are unchanged.
- Credits, `THIRD_PARTY_NOTICES.md`, `docs/design/game-ui.md` § Fonts; ADR 0052 marked superseded for the text font.
- Tests: `FontTests.TheDefaultGeistFacesReadWithLatinAndCyrillic`; `Label3DTests` now pins Geist as the default.
- Goldens (moltenvk and lavapipe): `ui-widgets`, `ui-settings-menu`, `ui-crash-prompt`, `ui-markers`, `label3d`,
  `label3d-layout`, `label3d-batch`. All 23 Demo screenshots in `docs/images/demo/`.

## Decisions

- [ADR 0294](../decisions/0294-geist-default-ui-font.md): Geist default, Lato kept. The owner chose Geist from harness
  screenshots of nine fonts.

## Dead ends

- `just render-tests-linux --filter "A|B"`: the recipe's shell splits on `|`; call `build/linux/run.sh render --filter`
  directly for an OR filter.

## Verified

- `just build`, the Release build (`-warnaserror -p:CompileShaders=false`), `just format-check`, `just shaders-check`,
  `just workflow-check`: pass.
- `just test`: 4001 passed, 1 failed (`FreeListBlockTests.AFragmentedBlockWithinItsRegionCapacityAllocatesNothing`, an
  allocation count, while the render tests ran at the same time); alone it passes (15/15). Demo tests: 145 passed.
- `just test-render` (moltenvk): 250 passed, the 7 font goldens failed as expected; after `UPDATE_GOLDENS=1` on those
  tests they pass (9/9). Lavapipe in Docker: the 7 recorded, then the UI and Label3D tests 20/20, "Every compared frame
  has a golden."
- `just docs-build`: 85 pages built, Geist copied to the site's assets.
- Looked at the new `ui-widgets` and `label3d-layout` goldens and the Demo's settings screenshot: Geist everywhere; the
  Cyrillic label now draws in Geist instead of the fallback.

## Not verified

- The full moltenvk render suite was not re-run after the golden update (only the 7 changed tests; nothing else changed).

## State changes

- None.

## Next

- Harness: after the owner releases the engine, bump `MainframeEngineVersion` and add Settings › UI font (Geist, Lato).
- Separate issue: .NET's time format puts U+202F (narrow no-break space) in "11:21 PM", which neither Geist nor Lato has;
  the Demo's save slots show a missing-glyph box.

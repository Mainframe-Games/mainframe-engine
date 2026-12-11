# Plan: Geist as the default UI font

**Status:** done, see [log](../logs/2026-12-11-geist-ui-font.md)
**Docs:** [game UI § Fonts](../../docs/design/game-ui.md), [ADR 0052](../decisions/0052-bundled-ui-fonts.md) (bundled fonts),
[docs site](../../docs/design/docs-site.md)
**Started:** 2026-12-11

## Goal

UI text is easier to read: Geist (OFL 1.1, Vercel, v1.10.0 static TTFs) replaces Lato Latin as the font every engine
default uses. Lato stays bundled and loadable as `LatoLatin`, so games that name it keep working and the harness can
offer it as a choice. The owner picked Geist from harness screenshots against Inter, IBM Plex Sans, Source Sans 3,
Instrument Sans, DM Sans, Hanken Grotesk and Figtree.

## Not in scope

- The harness (part two, after the owner releases the engine): bump `MainframeEngineVersion`, a Settings › UI font
  choice (Geist default, Lato) saved in `HarnessSettings` and applied live.
- Code fonts: Roboto Mono stays.
- A font option in the engine's `SettingsMenu`; the editor (frozen Game mode, its own repo).
- Tests that use Lato as a fixture font (metrics, wrapping, font loading, the render-test host's own RCSS and the
  `mfrmlui` smoke test): Lato is still bundled, so they stay as they are.

## Steps

- [x] `MainframeEngine/Assets/UI/fonts/`: `Geist-Regular.ttf`, `Geist-Bold.ttf`, `Geist-Italic.ttf` and `OFL-Geist.txt`
      from the v1.10.0 release. Verified by: `UiServer` loads them (family `Geist`) in a unit test.
- [x] Defaults to Geist: `widgets.rcss`, `loading.rcss`, `markers.rcss`, `Label3D.DefaultFontPath`, the `mfe anim
      render` contact sheet, the Demo's `terminal.rml` and `MusicVisualizer2D`. Verified by: `git grep LatoLatin` shows
      only the font files, their licence, notices, history and the out-of-scope tests.
- [x] Credits (`credits.rml`), `THIRD_PARTY_NOTICES`, `docs/design/game-ui.md` § Fonts, the docs site (`sync-docs.mjs`,
      `theme.css`), a decision superseding the font choice of ADR 0052. Verified by: `just workflow-check`,
      `just docs-build`.
- [x] Goldens that change (`just golden-update`, moltenvk; `just render-tests-linux` for lavapipe) and the Demo
      screenshots (`just demo-screenshots`). Verified by: the owner inspects the PNGs.
- [x] Gates (`.agents/workflow.md#gates`), log, PR. Verified by: each gate's output.

## Done when

- Every engine default (widget library, loading screen, markers, `Label3D`, the CLI contact sheet, the Demo) renders
  Geist; `LatoLatin` still loads by name.
- `git grep -n LatoLatin -- ':!*.ttf'` lists nothing outside the font licence, notices, decisions, history and the
  fixture tests named above.
- All gates pass; changed goldens and Demo screenshots are inspected by the owner.

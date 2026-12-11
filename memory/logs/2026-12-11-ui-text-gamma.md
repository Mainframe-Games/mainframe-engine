---
summary: >-
  UiServerOptions.TextGamma (default 1, off): glyph atlases get coverage c^(1/gamma) when RmlUi generates them, so light
  text on dark draws fuller, as browsers on macOS do. For the harness (1.5); games render as before.
---

# 2026-12-11: UI text gamma

Branch `feature/ui-text-gamma`. Small change, no plan.

## What changed

- `UiServerOptions.TextGamma` (positive, default 1). `VulkanUiRenderer.GenerateTexture` maps each glyph pixel's
  coverage through `TextGammaTable` (`255·(c/255)^(1/gamma)`) via `ApplyTextGamma`; glyph pixels are white
  premultiplied (colour equals alpha), so colour glyphs are untouched, and images never pass through it (`LoadTexture`).
  The copy is pooled; atlas generation only, nothing per frame.
- `docs/design/game-ui.md` § Fonts: Text gamma.
- Test: `UiHelperTests.TextGammaFillsGlyphCoverageAndLeavesColourPixels`.

## Decisions

- Opt-in, default 1: the owner wants the harness's text fuller (it read thin next to Claude Desktop) without changing
  any game's look. The owner picked 1.5 from screenshots of 1, 1.5 and 2 (a prototype on the harness).
- On the CPU at atlas time, not in the UI shader: the shader cannot tell glyphs from images, and the atlas is built once.

## Dead ends

- None.

## Verified

- `just build`, Release `-warnaserror -p:CompileShaders=false`, `just format-check`, `just shaders-check`: pass.
- `just test`: 4000 passed (5 skipped). `just test-render` (moltenvk): 257/257, goldens unchanged.
- The prototype (same curve, an env var) on the harness: fuller strokes at 1.5, colour and icons unchanged.

## Not verified

- No render test runs with `TextGamma` above 1 (no golden for it); the default path is unchanged, so the goldens are.

## State changes

- None.

## Next

- Harness: after the next engine release, bump `MainframeEngineVersion` and set `Ui = new UiServerOptions { TextGamma = 1.5f, … }`.

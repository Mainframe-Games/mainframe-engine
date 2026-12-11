# ADR 0294 — Geist is the default UI font; Lato stays bundled

- **Date:** 2026-12-11
- **Status:** accepted
- **Docs:** docs/design/game-ui.md (Fonts), memory/plans/2026-12-11-geist-ui-font.md, supersedes the text-font choice of
  [ADR 0052](0052-bundled-ui-fonts.md)

## Context

The owner found UI text hard to read in the harness and the engine's widget library. Lato Latin (ADR 0052, taken from
RmlUi's samples because no download was assumed) is thin with a small x-height, which reads poorly at the 11–13 dp
sizes app UIs use. The owner compared harness screenshots in Lato, Inter, IBM Plex Sans, Source Sans 3, Geist,
Instrument Sans, DM Sans, Hanken Grotesk and Figtree, looking for the feel of the Claude desktop app's typeface.

## Decision

Bundle **Geist** 1.10.0 (Vercel, SIL OFL 1.1; the upstream release's static regular, bold and italic TTFs,
`font-family: Geist`, `OFL-Geist.txt`) and make it the font every engine default uses: the widget library, the
loading screen, markers, `Label3D.DefaultFontPath`, the `mfe anim render` contact sheet, the Demo and the docs site.
Lato Latin stays bundled and loaded (`font-family: LatoLatin`), so games that name it keep working and apps (the
harness) can offer it as a choice. Roboto Mono stays the monospace font.

## Ruled out

- Anthropic Sans, the Claude app's font: proprietary, cannot be shipped.
- Inter: the most legible at small sizes, but the owner preferred Geist's look.
- Dropping Lato: breaks games whose RCSS names `LatoLatin`, and the harness wants it as an option. ~450 KB is cheap.
- Cutting static faces from Google Fonts' variable Geist: upstream ships hinted static TTFs.

## Consequences

- Text is wider than Lato's: fixed-width UI written for Lato may wrap sooner. Goldens with widget text changed.
- Geist covers Latin, Cyrillic and Greek (Lato Latin covered Latin only); CJK still needs fallback faces.
- The package carries both text fonts (~380 KB Geist, ~450 KB Lato).

## Revisit when

- A game or the owner finds Geist hard to read at some size, or needs a script it lacks.

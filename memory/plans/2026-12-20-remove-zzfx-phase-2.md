# Plan: Remove ZzFX, phase 2 — `mfe sfx` placeholders rendered with SoundFlow

**Status:** done (one PR with [phase 1](2026-12-20-remove-zzfx-phase-1.md))
**Docs:** [Remove ZzFX proposal](../../docs/design/future/remove-zzfx.md) (phase 2 of its task list, the "`mfe sfx`"
section and its scenarios), [Audio](../../docs/design/audio.md#placeholder-sounds-mfe-sfx),
[ADR 0304](../decisions/0304-remove-zzfx.md)
**Started:** 2026-12-20

## Goal

`mfe sfx list` shows seven placeholder recipes, and `mfe sfx render` writes them as 44.1 kHz mono 16-bit WAVs built
from SoundFlow's own components, the same bytes for the same recipe and seed.

## Not in scope

- Run-time synthesis: the engine runtime stays without it.
- Using the placeholders in the Demo (it plays recordings).

## Steps

- [x] 1. Spike: render SoundFlow 1.4.2's `Oscillator`, `EnvelopeGenerator` and `Filter` with no device. Verified by: a
  scratch program printed a sine, an envelope and a filtered sawtooth; SoundFlow's noise differed between two renders
  (not seedable), so noise comes from a seeded `SoundComponent`.
- [x] 2. `Tools/MainframeEngine.Cli/Sfx/` (`SfxRecipe`, `SfxRecipes`, `SfxRenderer`) on the engine's `NullAudioEngine`
  (`InternalsVisibleTo` `mfe`), and `SfxCommands` (`list`, `render <recipe>|--all -o … [--seed n]`) wired into
  `MfeCli`. Verified by: `dotnet build Tools/MainframeEngine.Cli` with 0 warnings; a manual run wrote seven WAVs.
- [x] 3. `MfeSfxTests`: `RenderIsDeterministicForASeed`, `RenderAllWritesEveryRecipe`, `UnknownRecipeFails`. Verified
  by: all pass.
- [x] 4. Docs: `docs/design/audio.md` "Placeholder sounds (`mfe sfx`)", `AGENTS.md` (CLI line, `just mfe`). Verified by:
  `just docs-build` succeeds.
- [ ] 5. Gates, shared with phase 1 (its step 8). Verified by: each exits 0.

## Done when

- `just mfe sfx list` prints seven recipes.
- `just mfe sfx render coin -o x.wav --seed 7` twice gives identical files (`RenderIsDeterministicForASeed`).
- `just mfe sfx render nope -o x.wav` exits 2 and names `mfe sfx list` (`UnknownRecipeFails`).
- The gates exit 0.

## Open questions

- Do the seven recipes sound usable? Owner listens (proposal Human checklist).

---
summary: >-
  ZzFX left the engine (ADR 0304): the Demo plays Kenney CC0 recordings, the Sound FX scene is gone, an old scene naming
  ZzfxStream loads with the member empty, and `mfe sfx` renders placeholder WAVs through SoundFlow's own components.
---

# 2026-12-20: Remove ZzFX

Branch `feature/remove-zzfx`. Proposal [remove-zzfx.md](../../docs/design/future/remove-zzfx.md) (built), plans
[phase 1](../plans/2026-12-20-remove-zzfx-phase-1.md) and [phase 2](../plans/2026-12-20-remove-zzfx-phase-2.md), both
in one PR at the owner's request.

## What changed

- Deleted `Zzfx`, `ZzfxParameters`, `ZzfxShape`, `ZzfxStream`, `ZzfxPresets`, `ZzfxTests`, the reference vectors and
  their notice. `PitchRandomness` and `AudioStreamGenerator` stay.
- `Codecs.ResourceCodec`: a typed resource member that references a `MissingResource` loads empty instead of failing.
- Demo: `click_blip.ogg` and `chime.ogg` from Kenney's Interface Sounds (CC0), `Assets/Audio/SOURCES.md`,
  `DemoAudioSourcesTests`; the Sound FX scene, its presets, panel, tests, nav entry and screenshot removed; scenes and
  catalogs regenerated.
- `mfe sfx list|render`: seven recipes rendered with SoundFlow's `Oscillator`, `EnvelopeGenerator` and `Filter` on the
  engine's `NullAudioEngine` (`InternalsVisibleTo` `mfe`).

## Dead ends and gotchas

- The proposal assumed the resource table's `MissingResource` made old scenes load. It does only for untyped slots: a
  typed member (`AudioPlayer.Stream`) threw "is a MissingResource, not a AudioStream". Fixed in the codec.
- SoundFlow 1.4.2's `Oscillator` noise is unseeded: two renders differ. Seeded noise is its own `SoundComponent`.
- Kenney's download button fetches `https://kenney.nl/download-link/<id>` for a signed URL; it answers only with the
  asset page's cookies.
- A fresh worktree needs `git submodule update --init --recursive` (Spine) before it builds.
- `demo_loop.mfsong` looks unused once Sound FX is gone, but the editor's `readme-screenshots.qa` opens it: kept.

## State changes

- `state: add "The engine ships no sound synthesis: games bring recordings; mfe sfx renders placeholder WAVs (ADR 0304)."`
- `milestones M7: edit row "Audio preview in the editor (FileSystem/inspector previews, ZzFX sound designer)": the engine no longer has ZzFX (ADR 0304); the sound designer leaves with the editor's follow-up`

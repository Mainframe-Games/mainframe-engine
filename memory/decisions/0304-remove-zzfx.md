# ADR 0304 — ZzFX leaves the engine; games bring recorded sounds

- **Date:** 2026-12-20
- **Status:** accepted
- **Docs:** docs/design/future/remove-zzfx.md, docs/design/audio.md#sounds-and-generators,
  memory/plans/2026-12-20-remove-zzfx-phase-1.md
- **Supersedes:** [ADR 0143](0143-zzfx-sound-generator.md)

## Context

ADR 0143 ported ZzFX 1.4.0 so games had small sound effects before anyone recorded or bought audio. ZzFX builds every
sound from one oscillator, noise and a simple envelope, so its sounds are retro and synthetic. The owner replaced them
in every project and does not want synthesised effects in the engine. Recordings that games may use freely are easy to
get: CC0 packs (Kenney, Freesound filtered to CC0) and the Sonniss GDC bundle (royalty-free, no attribution).

## Decision

- Delete `Zzfx`, `ZzfxParameters`, `ZzfxShape`, `ZzfxStream` and `ZzfxPresets`, their tests and reference vectors, and
  the notice. The engine runtime ships no sound synthesis.
- Keep `AudioStream.PitchRandomness` and `AudioStreamGenerator`: neither is ZzFX-specific, and random pitch per play is
  how a recording avoids sounding repeated.
- A file that still names `ZzfxStream` loads. The resource table already kept an unknown type as a `MissingResource`;
  a typed resource member that references one is now left empty instead of failing the load (`Codecs.ResourceCodec`).
  The table's warning names the file.
- The Demo plays Kenney CC0 recordings, listed with their licences in `Examples/Demo/Assets/Audio/SOURCES.md`; the
  Sound FX scene is gone.
- Placeholder sounds, when a project needs them, come from a build-time `mfe sfx` command that renders recipes through
  SoundFlow's own synthesis components into `.wav` files (proposal phase 2). The runtime stays free of synthesis, and game
  code still never calls SoundFlow.

## Ruled out

- Keeping ZzFX beside recordings: the owner does not use its sounds, and it is 1,100 lines with tests to maintain.
- Shipping a sound library in the engine package: each game owns its sounds and their licences.
- A migration that rewrites `ZzfxStream` into a rendered file: the sounds are not wanted, and the warning is enough.
- Sonniss files in the Demo: not until its licence is confirmed to allow a public repository.

## Consequences

- Scenes and `.mfres` files that used `ZzfxStream` load silent until they point at a recording (breaking; release notes).
- The editor's Music ZzFX instrument and sound designer, and the Forest's ZzFX birds, must change before those repos
  bump to this engine release.
- Any typed resource member that references an unknown resource type now loads empty instead of throwing.

## Revisit when

- A game needs sounds generated at run time (parameters that change per play), which pre-rendered files cannot give.

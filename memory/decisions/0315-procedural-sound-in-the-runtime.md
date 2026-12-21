# ADR 0315 — Procedural sound returns to the runtime: modal impacts and granular textures

- **Date:** 2026-12-21
- **Status:** accepted
- **Docs:** docs/design/future/audio-2.md (Procedural sound), docs/design/audio.md
- **Supersedes:** the runtime half of [ADR 0304](0304-remove-zzfx.md) ("the engine runtime ships no sound synthesis")

## Context

ADR 0304 removed ZzFX because its single-oscillator sounds were retro and the owner replaced them in every project. It
kept synthesis out of the runtime and named when to revisit: a game needs sounds generated at run time, with parameters
that change per play. MOTH needs impacts that follow the object, material and force of each hit, and footsteps that
follow surface and gait; the owner wants realistic generated sounds in 2.0, not chiptune.

## Decision

- The runtime gains two voice sources on the audio thread: **modal synthesis** (`ModalSource`, `ImpactSound`) for
  impacts, and **granular synthesis** (`GranularSource`, `GranularSound`) for textures such as wind, fire, rain, crowds
  and footsteps.
- Both start from real material: modes fitted to recordings of real hits, grains cut from recordings. Neither ships an
  oscillator voice for game sounds.
- Both are seeded, allocate nothing after play, and use the existing voice pool, buses and spatialisation.
- Authoring (mode fitting, auditioning, grain editing) lives in the DAW package, not the runtime.
- Game code still never calls SoundFlow; `mfe sfx` keeps rendering placeholders and learns the new recipes.

## Ruled out

- **Bringing ZzFX back:** its sounds are what the owner removed.
- **Pre-rendered variations only:** files cannot follow per-hit impulse, size and material, and many variations cost
  memory.
- **Synthesis in the DAW package only:** shipped games play these sounds, so the runtime must have them.

## Consequences

- MOTH drives the first steps (impacts, footsteps). Modal impacts need physics contact reports with impulse and
  materials, which are added first.
- ADR 0304's other decisions stand: ZzFX stays deleted, and `ZzfxStream` still loads as a missing resource.

## Revisit when

- Fitted modes or granular textures do not reach the quality of recordings in MOTH's playtests.

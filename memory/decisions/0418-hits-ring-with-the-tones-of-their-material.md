# ADR 0418 — Hits ring with the tones of their material

- **Date:** 2026-12-25
- **Status:** accepted
- **Docs:** docs/audio/impacts.md

## Context

ADR 0315 has impacts made by modal synthesis in the runtime. docs/proposals/audio-2.md has the design from before entities; this records what differs or was left open there. Contacts tell how hard since ADR 0417.

## Decision

- **An `ImpactSound` is an `AudioStream`,** as granular sounds are (ADR 0420), so buses, voices, distance, walls and `.mfres` work as they do for recordings. What makes a sound while it plays shares one base, `SynthSource`.
- **The component is on the body and the audio server reads the contacts.** A game adds `ImpactSounds` and nothing else. It does not turn the contacts on: each reporting body costs a look-up in every step, and for a room full of crates it is cheaper to have only what moves report.
- **The hit is in the play command**, not in parameters that can move: it is over when it is heard.
- **Tones are turned points, not two-pole filters.** For low tones a filter in single precision is out of tune, and the point costs four multiplications instead of two.
- **The built-in materials are from physics:** the ratios of the tones of bars and plates, and one share of energy lost per swing for each material, so high tones are gone first. They were set by numbers, not by ear.
- **Loudness goes with the 0.75th power of the impulse** up to +6 dB. In proportion to it, light hits could not be heard beside hard ones.

## Consequences

- One resource does for objects of all sizes.
- The size of a convex or concave collider is not known: such a body sounds with the `Size` of its component or its sound.
- Scraping, rolling and fitting tones to a recording are not there.

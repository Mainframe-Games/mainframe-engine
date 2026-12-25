# ADR 0421 — What scrapes keeps its tones ringing

- **Date:** 2026-12-25
- **Status:** accepted
- **Docs:** docs/audio/impacts.md#scraping-and-rolling

## Context

docs/proposals/audio-2.md has scraping and rolling as the second step of #405: contacts that last drive the tones of an impact with noise. Contacts tell where and how fast since ADR 0417, for as long as they last.

## Decision

- **`ImpactSounds` does it too.** A crate that sounds when it lands and is silent when it is pushed would be the surprise. `SlideVolumeDb` turns it off.
- **The audio server reads the contacts of the last step from the physics,** without an event for each contact in each step. Games see `ContactBegan` and `ContactEnded` as before.
- **Scrape and roll are two speeds, taken from the motion.** The scrape is how fast the surfaces go past each other. The roll is the smaller of how fast the middle moves and how fast the surface turns, so that a wheel that spins in place only scrapes, and a crate that slides does not roll.
- **The load is the weight of the lighter body,** not the force of the solver, which Jolt does not hand out (ADR 0417). What is pressed against a wall is as loud as if it lay on the ground.
- **How loud and bright it is goes in at the tones,** worked out from the speed once in each block with the formulas of a hit, instead of a filter over the noise. Each tone is as loud as it would be however long it rings.
- **One voice for each body.** It is kept over gaps of 0.12 s, so that tiles and small bounces do not start it again.

## Consequences

- 2D games call `PlaySlide` themselves.
- The levels were set by numbers, not by ear.
- What the ground is made of is heard only when it has `ImpactSounds` itself; its roughness does not change the sound.

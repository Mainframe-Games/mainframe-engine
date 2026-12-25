# ADR 0417 — A contact tells how hard

- **Date:** 2026-12-25
- **Status:** accepted
- **Docs:** docs/physics/physics.md#contacts-and-triggers-of-entities

## Context

`ContactBegan` named two entities and nothing else (ADR 0353). Sounds of impacts (#405), sparks and the damage of a fall need the place, the direction and the force.

## Decision

- **`ContactBegan` has `Position`, `Normal`, `Velocity` and `Impulse`.** The first three are as `Body` sees it, so with two reports of one hit the normal and the velocity are opposite.
- **The velocity is from before the solver.** Afterwards a hit has already been stopped, and a slow landing looks like a hard one.
- **In 3D the impulse is estimated** from the velocity, the masses, the inertia at the point and the bounce, as the contact is added. Jolt does not hand out what its solver used, and a callback after it would need a second pass over all contacts.
  A crate that is hit while it stands against a wall takes more than the estimate.
- **In 2D it is what Box2D applied** (`totalNormalImpulse`).
- **Of several contacts between two bodies the hardest is told**, of ties the first in a fixed order, so that a run repeats on any number of cores.
- **Jolt's speculative contacts count when the bodies meet within the step.** Without that a fast ball that bounces was never reported: after each step it was some centimetres away.

## Consequences

- `mfjolt_read_touching` returns structs instead of numbers: the ABI of `mfjolt` is 0.4.
- A ball that bounces so fast that it is gone after the step begins and ends its contact in the next one.
- `ContactBegan` is a record: two are equal only when these are too. Compare `Body` and `Other`.

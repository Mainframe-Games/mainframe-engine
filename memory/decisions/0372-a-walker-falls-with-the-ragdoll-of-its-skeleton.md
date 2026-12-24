# ADR 0372 — A walker falls with the ragdoll of its skeleton

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/animation/entities.md#hits-and-falls

## Context

`ProceduralLocomotion3D` has a `Simulator`: a hit moves the upper body, a shove that no step catches knocks the character down, and it gets up. `WalkerCore`, which nodes and entities share (ADR 0359), called the simulator node itself, so a `Walker` could only stagger. Entities have ragdolls since ADR 0371.

## Decision

- **`WalkerCore` falls through a `WalkerRagdoll`**: let these bodies go, hold them again, shove one, tell where they are. A `PhysicalBoneSimulator3D` and a `Ragdoll` each have one. When it falls, how long it lies and how it gets up stay in one place.
- **The walker takes the `Ragdoll` of its skeleton by itself.** There is nothing to link. `Walker.UsesRagdoll` turns it off for a ragdoll that is a system's.
- **What the walker decides it writes into the components** (`Ragdoll.Simulated`, `RagdollBone.Simulated`, the strengths), where a system can read it. Shoves wait for the next step, in which the bodies are free.
- **Only the walkers that are hit, fall or get up run on the main thread**, as they write other entities. The rest of a crowd stays on the workers whether it has ragdolls or not.
- **`WalkerFell` and `WalkerGotUp` are events**, and `IsDown`, `IsGettingUp` and `IsReacting` are in the `Walker`.

## Alternatives

- **A field with the entity of the ragdoll**, as the node has a path: it could only ever name the skeleton that the walker knows.
- **Falls as a system of their own beside the walker**: the gait has to know when it is off its feet, and the get-up starts from the pose it last showed. Both would be shared state.

## Consequences

- A character that should stay down loses its `Walker`; its ragdoll goes on lying there.
- `mfe scene upgrade` converts `Simulator` and `ReactionTime`.
- For nodes too: the drives come back after a fall that began with a hit. They stayed at 0, so every later hit found a limp upper body.

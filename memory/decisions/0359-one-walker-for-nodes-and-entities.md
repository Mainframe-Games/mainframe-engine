# ADR 0359 — One walker for nodes and entities

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/animation/entities.md#walking

## Context

`ProceduralLocomotion3D` was almost 3,000 lines of gait, feet, balance and motion matching inside a node. Entities need the same, and the node goes away only at the end of 2.0. The upgrade must not change how a character walks.

## Decision

- **The walker is a class of its own, `WalkerCore`**, which asks a `WalkerHost` for what it needs from outside: where the body is, a ray, the camera, whom to tell. The node is one host, an entity the other. There is one copy of the walking.
- **A `Walker` component has what a system asks for and may read back**, in plain fields. What a kind of character shares is a resource, `WalkerSettings`. The state of the gait (feet, balance, blends) stays in objects that the world resource `Walkers` keeps by slot.
- **It sits on the body, not on the skeleton**, since it steers the body and the skeleton is often a child.
- **Its order is fixed**: it steers after `FixedUpdate`, so a system's wish counts in the same step, and poses after the clips and before `PostUpdate`, so it writes over them and systems over it.
- **Robots of separate parts mark their joints** with a `WalkerJoint`. Their transforms are copied into a pose, walked like a skeleton, and copied back.
- **What happens on the workers is told afterwards**, in the order of the entities, so a replay sees the same events.

## Alternatives

- **The state in components**: a dozen of them, hundreds of bytes, read by nothing but the walker, and rewritten for the maths to work on columns. The time is in rays and poses, not in reading the state.
- **A second walker written for entities**: two to keep the same until the node is gone.

## Consequences

- An entity walks as the node did, to 1 mm in the tests, at the same cost or a little less.
- Falls and the reaction of the upper body need a ragdoll, and come with joints for entities.

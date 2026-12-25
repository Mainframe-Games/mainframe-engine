# ADR 0369 — A joint is an entity of its own

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/physics/physics-joints.md#joints-of-entities

## Context

Bodies of entities (ADRs 0348, 0349) could not be joined. There are 14 types of joint nodes with 5 to 60 properties each, most of them the same limit, motor and spring under other names. A joint has two bodies, and a body can have many joints.

## Decision

- **An entity with a `BodyJoint3D` or `BodyJoint2D`**, not a component of one of the bodies. Its place is the anchor and the axes, as the node's is, so scenes convert one to one.
- **One component with a `Kind`, not one per type.** All have the same life: they join, break, are let go and are measured. One query does that. Every kind but the cone has at most one way that has settings, a `JointAxis`. Where there are more, a second component has them: `JointAxes3D` for six, `JointPull2D` for a pull to a place.
- **Limits, motors and springs are one struct, `JointAxis`.** They are off at 0, not by a flag of their own.
- **The place counts when the joint is made**, then it is kept in the bodies. Letting go and joining again does not move it. Asking for new bodies, or mending one that broke, does.
- **`Broken` is a field that the engine sets and the game clears**, with a `JointBroke` event. `Rebuild()` had no other use left.
- **What a joint measures is in a `JointState`** that a game adds to the joints it asks about. Reading every joint of a bridge back from the solver each step would be for nobody.
- **The nodes are described through the components.** `From(node)` is the converter's code and the node's own, so a kind cannot behave in two ways.

## Alternatives

- **A component on the second body:** saves an entity, but a wheel with a spring and a motor needs two, and a chain link one per neighbour.
- **A component per type:** 14 queries before and after every step, and a hinge that becomes a weld would be a structural change.
- **Jolt's own constraints:** ADR 0344 has why the engine has one of its own.

## Consequences

- A `BodyJoint3D` is 88 bytes, and a pin uses a third of them. Games have hundreds of joints, not a hundred thousand.
- A joint stays when its bodies are despawned. Give it a body as `Parent` to have it go too.
- Every joint is compared with what the solver has before each step, on one thread.

# ADR 0342 — 3D physics behind a backend seam

- **Date:** 2026-12-24
- **Status:** superseded by [ADR 0347](0347-jolt-is-the-3d-physics.md) (one library is left)
- **Milestone:** Jolt J1 (issue #393)
- **Docs:** docs/proposals/jolt-physics.md, docs/physics/physics.md#architecture

## Context

Jolt replaces Jitter2 in steps (ADR 0313): until J5 both exist, and the same physics tests must run on both. `PhysicsSpace3D` mixed what the engine
does for nodes (records, pending changes, interpolation, signals) with Jitter2 calls.

## Decision

- **`PhysicsBackend3D`**, an internal abstract class, is what a physics library does for one space: bodies, shapes, the step, what touches what, the
  queries of `PhysicsDirectSpaceState3D` and those of characters. `PhysicsSpace3D` keeps the rest and names no library type.
- **`JitterBackend3D`** is the code that was in the space, moved, not changed.
- **Bodies are named by their `BodyRecord3D`**, and a backend keeps its handles in fields of the record: no lookup per call.
- **Contacts come as lists of touching bodies.** Which of them are new, the signals and their order stay in the space, so they are the same on
  every backend.
- **Joints stay on Jitter2** and reach its world directly until J3, which moves them.

## Ruled out

- **An interface per body:** an object and an indirection more for every body, for a seam that goes away with Jitter2.
- **A second `PhysicsSpace3D` for Jolt:** two copies of the interpolation and signal code, which is where the subtle rules are.

## Consequences

- One virtual call per body and property in a step; `Step1kRigidBodies3D` and `Raycast10k3D` measure the same as before, still 0 B.
- When Jitter2 goes (J5), `PhysicsBackend3D` can go too, with the Jolt class in its place.

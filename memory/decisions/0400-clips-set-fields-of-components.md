# ADR 0400 — Clips set fields of components

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/animation/entities.md#values

## Context

`Animator` ([ADR 0356](0356-animators-play-the-clip-a-component-names.md)) played transform tracks and events, and left out value, bezier, method and audio tracks: they name a property, a method or a player node. A
flickering lamp or a door that turns in 2D (which has no transform tracks) needed a system of its own. The node tree cannot go before entities play every clip that nodes play (#380).

## Decision

- **A value track names a field: `OmniLightSource.Energy`,** or `Energy` alone where only one component of the entity has it. Two that have it are an error that names both, not a choice made in silence.
- **Fields are reached through the `ComponentSchema`** that the generator writes for scene files. So there is no second list of what can be animated, no reflection, and a game's own `[Component]` works without a word more.
- **`Position`, `RotationDegrees` and `SkewDegrees` stand for the place.** Clips of nodes use them, and most play as they are. The degrees about each axis are kept beside the rotation, because those read back from a quaternion jump past 90°.
- **An `AnimationTarget` names the entity,** as for transform tracks. It no longer needs a `LocalTransform`.
- **A method key is a `ClipEvent`** with the method's name, target and arguments. Entities have no methods; what one would do is a system.
- **An audio key sets the `AudioEmitter` of its target and plays it.** The sound then belongs to the emitter: a clip that ends does not stop it.

## Consequences

- Values are written on the job workers with the poses, and only when they differ, so a lamp that holds its value does not make its chunk look changed.
- A clip now writes the places of only those targets that it moves. Before, every target of the animator was put back each frame.
- A field inside a struct in a component (`Shadow.Bias`) cannot be named. `mfe scene upgrade` reports such a track.
- `mfe scene upgrade` takes these tracks along and reports those whose property has no field.

# Physics

3D physics runs on Jitter2 and 2D physics on Box2D, each behind an engine server that steps on a fixed 60 Hz tick.
Bodies are nodes (`StaticBody`, `RigidBody`, `CharacterBody`, `Area`) with collision shapes as children. Moving bodies
are interpolated between steps for smooth rendering, and games query the world with ray, shape and overlap tests.
Joints connect bodies, and ragdolls drive a skeleton from simulated bones.

## Pages

| Page | What it covers |
|---|---|
| [Physics](physics.md) | Physics servers, bodies, shapes, character movement, areas, queries and interpolation, in 2D and 3D |
| [Physics joints and ragdolls](physics-joints.md) | Joint types, the six-degree-of-freedom joint, `Ragdoll3D` and physical bones |

## Planned

Proposals for work that is not built yet, or that records how a shipped feature was designed.

- [Moving 3D physics to Jolt](../proposals/jolt-physics.md): Jolt behind an own `mfjolt` shim in place of Jitter2 in 2.0

## Related

- [Navigation](../navigation/README.md): maps baked from physics shapes
- [Animation](../animation/animation.md): hit reactions and falls that use the ragdoll

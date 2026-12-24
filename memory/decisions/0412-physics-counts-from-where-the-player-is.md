# ADR 0412 — Physics counts from where the player is

- **Date:** 2026-12-25
- **Status:** accepted
- **Docs:** docs/physics/physics.md#far-from-the-origin, docs/proposals/world-coordinates.md

## Context

ADR 0313 keeps Jolt in single precision and shifts its origin; ADR 0323 gives every physics space an origin cell of its own. Nothing moved it yet (#447). Two places could move: `World3D.OriginCell`, which every
subsystem already subtracts, or an origin only the physics knows.

## Decision

- **Only the physics moves.** `PhysicsSpace3D.Origin` is subtracted where numbers go into Jolt and added where they come out. Moving `OriginCell` would change every position a game, a walker's planted foot or a
  flying particle has kept.
- **`OriginCell` no longer moves entities.** Half of the engine read an entity without a `WorldCell` as in cell (0, 0, 0), as the docs say, and half as in `OriginCell`. Now all of it does the first.
- **It follows `StreamingSource`s, else the camera**, read from their components and not from the renderer, so a replay without a window moves it in the same step.
- **2 km, not 4.** A move costs 4 ms with 20,000 bodies, so there is no reason to let precision fall further. Inside 2 km nothing differs from before.
- **No new native call.** Every body is placed again and the search tree is rebuilt. Jolt keeps contacts relative to the bodies, so they survive, and nothing wakes. Joints to the world are made again, because
  their frame is in the world.
- **Bodies that the simulation does not move take their place from the components** in a move: that is exact near the new origin, where the old number was rounded.

## Consequences

- 20 km out a scene gives the same bits as at the origin.
- One space still spans some 8 km: players further apart than that on one server need a space each, which there is not.
- Queries in one vector have the precision of a float from `OriginCell`: 2 mm at 20 km.
- The walk that tests this found that a runner hopped at seams between level pieces of ground: the edge of the next piece, a centimetre under the foot, counted as a slope. Only the closest floor turns a character now.

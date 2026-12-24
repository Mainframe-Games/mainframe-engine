# ADR 0397 — Light probes are baked from the entities of a world

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/rendering/lights-of-entities.md#baking-probes, docs/rendering/lighting.md#light-probes

## Context

Entities could draw a bake (`LightProbes`, ADR 0340) but only a `LightProbeVolume` could make one, and it read nodes only. Before the node tree goes (#380), a world has to bake its own probes: all of ADRs 0170, 0300 and 0310, which are
the bake in the background, the bounce that follows the sun, and the re-bake near what was built.

## Decision

- **`ProbeBaking` is the baking without a node or an entity**, as for terrain, water and trees. The node and the service for entities both run on it.
- **Drawing and baking are two components.** A game that ships a bake needs only `LightProbes`; `LightProbeBake` has the box and a shared `LightProbeBakeSettings`.
- **Every bake reads both** nodes and entities while there are both, whoever asked for it, so a scene can be ported piece by piece.
- **What is baked is read in a stable order**, by kind and then by place, not by chunk: entities move between chunks when a component is added, and the hash that says whether a bake is current must not change with them.
- **`GIMode` moves to `MeshInstance` and `MultiMeshInstance`**, `Static` by default as on nodes.
- **Calls go through a world resource, results come as events**, as for other services.

## Consequences

- A converted scene is read in another order, so its bake counts as stale until it is baked again.
- A bake sees entities where they were at the end of the last frame.
- With `Static` as the default, a moving mesh whose game does not say `Dynamic` leaves its shade in a bake, as with nodes.

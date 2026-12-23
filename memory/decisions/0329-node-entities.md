# ADR 0329 — Nodes are mirrored in the ECS, not stored in it

- **Date:** 2026-12-23
- **Status:** accepted
- **Docs:** docs/engine/transforms.md#nodes, docs/engine/ecs.md#in-a-scene-tree

## Context

Issue #365 asks for `Node3D` and `Node2D` as facades over the transform components: the same API, with the components behind it.
Until phase 7 deletes the nodes, systems and nodes have to work on the same objects. Nodes promise things a component cannot give:
a global transform that is right as soon as something above it was set, transforms outside a tree and on loading threads, and
engine hooks that run when one changes.

## Decision

- **A node keeps its fields, and its entity has the same transform.** `NodeEntities.Sync` carries what was written either way,
  around every schedule. It visits only nodes that were set and chunks a system wrote. The node wins when both were written.
- **`SceneTree.World` is made on first use.** Before that no node has an entity and nothing is spent on it.
- **The tree runs the schedules** at fixed places of its frame, with the time in `ScheduleTime`. This was planned for phase 6 with the
  rest of the gameplay API, but without it no system could move a node.
- Physics keeps writing poses to nodes. Writing `GlobalTransform` in bulk comes with the bodies' components in phase 5.

## Alternatives

- **Store the transform only in the component.** Every property read would then look an entity up, a node outside a tree needs
  the fields anyway, and a lazily worked out global transform in the column would hide changes from the propagation, which skips
  what is up to date.
- **Entities for all nodes, always.** Costs every 1.x game a spawn per node and a pass per frame that nothing reads.

## Consequences

- With a world, a node's transform is stored twice until phase 7.
- Between two schedules a node and its entity can differ.
- An entity attached to a node stays, as one without a parent, when the node is freed.

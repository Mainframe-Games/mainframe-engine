# ADR 0330 — Prefabs are captured from a world and copied by column

- **Date:** 2026-12-23
- **Status:** accepted
- **Docs:** docs/engine/ecs.md#prefabs, docs/proposals/ecs-migration.md

## Context

Streaming a world in cells needs 100,000 entities created in 2 ms or less, so issue #440 pulls bulk prefab spawning forward from
ECS phase 6. The file format and authoring stay there. Entities refer to each other, and a copy has to refer to its own.

## Decision

- **A prefab is captured from a `World`**: an entity with what is attached to it, or everything. There is no second way to describe
  entities, and a loader can build a cell in a world of its own on another thread and hand over the prefab.
- **It is stored as chunks are**, a column per component and set of components, so spawning is block copies plus one pass over the
  entity table.
- **A component names its `Entity` fields** by implementing `IEntityReferences`. The world asks a default value once per type for the
  offsets of the fields, and remaps by offset.
- `World.Despawn(Query)` empties whole chunks, for the way out.

## Alternatives

- **Find `Entity` fields by reflection.** Nobody could forget one, but every generic method that takes a component would have to
  promise the trimmer its fields.
- **Merge the staging world's chunks into the main world** without copying. Indices still have to be remapped, chunks would be
  left partly filled, and it only works for one copy. It can come later under the same API.

## Consequences

- A component that has an `Entity` field and does not implement the interface keeps a handle from the world it was captured in. An
  analyzer rule could find most of them.
- Spawned trees are attached entities, so the next propagation builds the hierarchy index again.

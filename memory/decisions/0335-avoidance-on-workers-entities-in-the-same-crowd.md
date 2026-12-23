# ADR 0335 — Avoidance runs on the workers, and entities join the nodes' crowd

- **Date:** 2026-12-23
- **Status:** accepted
- **Docs:** docs/navigation/navigation.md, docs/proposals/ecs-migration.md

## Context

Issue #369 wants avoidance as components and a system, at ten times the count for the same cost per agent. The step already gathered every
agent into an array and solved them one after another on the main thread. Games keep their nodes until phase 6, so a crowd of entities
has to share a map with a player that is a node.

## Decision

- **The step solves its bodies as one job**, 32 a chunk. An agent reads only what was gathered and writes only its own result, so the
  result has the same bits on any number of workers. Below 384 bodies the main thread does them: waking workers cost more.
- **Entities are gathered into the same step as nodes.** `AvoidanceAgent2D` holds the settings, `AvoidanceVelocity2D` what the entity
  wants and what is safe, `AvoidanceObstacle2D` a round obstacle. They are on the map of the tree's root.
- **An entity avoids with the velocity it wants until that is written again.** A node has to submit one every tick; a column has no
  such event, and a flag to raise each tick would be one more thing to forget.
- **The safe velocity is read in the next tick.** The step runs after `FixedUpdate`, where nodes have it, so both see the same positions.
- **Polygon obstacles stay nodes** until something without a node needs one.

## Alternatives

- **A system of its own in `FixedUpdate`.** Entities and nodes would not see each other, or each would need the other's bodies copied.
- **A grid kept from tick to tick.** Everything in a crowd moves every tick, and building it is a small part of the step.

## Consequences

- 2,560 agents in ten circles cost less than half as much each as 256 did before, on 4 cores.
- `VelocityComputed` is raised on the main thread after every result, in the order it was.

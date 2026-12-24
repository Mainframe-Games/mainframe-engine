# ADR 0403 — The nodes of 1.x are data beside `mfe`

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/assets/entity-scenes.md#from-nodes, docs/proposals/ecs-migration.md

## Context

`mfe scene upgrade` loaded a scene of nodes with the engine and converted those nodes. The engine is about to lose its nodes (#381), and games on 1.x still have to upgrade after that. Most render tests are
scenes built of nodes too, and rewriting each of them by hand would change what they test.

## Decision

- **`Tools/MainframeEngine.Upgrade` has the node types of 1.x as plain classes:** the same names, exported properties and defaults, and no behaviour. No game references it, and it is not in the engine's
  package.
- **`NodeScene` reads formats 1 and 2** into them, with migrations, scenes within scenes, overrides and models. It uses the engine's document parser and value codecs, which resources need as well.
- **`NodeSceneConverter` moved there** and takes those nodes. The engine has none any more.
- **The types are found by reflection,** not by the engine's generator: the library runs in a tool, never in a trimmed game, and the engine's type registry must not have two types of one name.
- **A type of a game becomes a `MissingNode`,** which keeps its name and properties, so the problem can say that the game has to write a component.

## Consequences

- The engine's nodes can be deleted without touching the upgrade.
- A node type is written down twice until then. Their properties were compared once, each of them changed on its own and all together, with 5,374 scenes through both converters: the same entities and the
  same problems, but for the wording of two of those.
- Tests that hold live nodes against entities copy the nodes over (`NodeTwins`), until they go with the nodes.
- `NodeSceneConverter.Add` takes a class that derives from the library's `Node`. The method was new in 2.0, so no released game is affected.

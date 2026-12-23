# ADR 0357 — A model loads as entities, and stays a reference in scene files

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/assets/entity-scenes.md#models

## Context

`mfe scene upgrade` refused every scene with a model in it, and code had no way to spawn one as entities. [Scenes of entities](0354-scenes-of-entities.md) could refer to other scenes, but saving wrote those out as entities, which for a model would put its meshes and clips into the JSON.

## Decision

- **`Load<EntityScene>` on a model converts the imported node tree** with `NodeSceneConverter`, once per loaded model. Meshes, materials, skins and clips are the same resources as those of the nodes. The importer itself builds nodes until they are deleted.
- **It belongs to the model's cache entry.** References to it count for the model.
- **The `Animator` sits on the entity of the player's parent**, the root for a model. A game that spawned a prefab holds the root and needs to find nothing. The converter does the same for players in scenes.
- **An `EntityScene` remembers which entities came from another** (`SceneInstance`). The writer compares them with a fresh copy and writes the fields that differ.
- **The converter follows a model's nodes beside those of the import**, converts only the ones that a scene changed, and attaches what a scene added.
- **What a file cannot say is an error**, never written differently: an entity or component taken out of a model.

## Alternatives

- **A second importer that builds entities**: two readers of every model format to keep the same, for as long as nodes exist.
- **Write models out as entities**: megabytes of JSON, and a changed model file would change nothing.

## Consequences

- When the node tree goes, the importer has to build the entities itself. The tests here then hold it to the same result.
- `FromWorld` still writes everything out: a world does not know where its entities came from.

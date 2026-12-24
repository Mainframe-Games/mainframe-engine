# ADR 0402 — Models are read into parts

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/assets/entity-scenes.md#models, docs/assets/asset-pipeline.md

## Context

`ModelImporter` built a model of nodes. Its entities ([ADR 0357](0357-models-stay-references.md)) were those nodes put through `NodeSceneConverter`, so a game of entities still made a node tree for
each model it loaded, and the importer stood in the way of deleting the nodes (#381).

## Decision

- **The importer reads a file into `ModelPart`s:** a tree of places, meshes, bones, attachments and clips, with names that are unique under a parent. Merging `_LODn` meshes and generating levels work on
  those.
- **`ModelPart.ToEntities` and `ModelPart.ToNodes` are the only code that knows what they become.** When the nodes go, `ToNodes` is deleted and nothing else in the importer changes.
- **The entities are the ones that the nodes converted to,** with the same names and in the same order, so scene files that refer to a part of a model stay valid. A test compares both ways for the character,
  the test model and a model with every kind of part.

## Consequences

- A model that is loaded as entities makes no nodes.
- Places come straight from the file instead of through a matrix, so they differ from before by rounding.
- A linked library whose clips set a field that the model does not have no longer keeps the model from loading. The `Animator` says so when it plays the clip.

# ADR 0354 — Scenes of entities are flat lists that load as named prefabs

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/assets/entity-scenes.md

## Context

Games of systems (ADR 0351) built their levels in code only. Scene files held nodes. The proposal asked for a format 3 of `.mfscene`: a flat list of entities with component values, read by generated code.

## Decision

- **The same extension, told apart by `format`.** Node scenes stay at 2 until they are deleted. `EntityScene` and `PackedScene` are separate types, and each says so when it is given the other's file.
- **A file loads into a world of its own and is captured as a `Prefab`** (ADR 0330). There is one way to make many entities fast, and a level is one large prefab. Names are kept beside it as numbers.
- **`[Component]` on a struct generates a `ComponentSchema`** from its public fields. What the engine keeps for itself in a component was internal already, so the visibility of a field decides, and no field needs an attribute.
- **Defaults come from the parameterless constructor**, and files hold only what differs. The engine's components got such constructors: `new LocalTransform()` is now the identity, where it was all zeros. `default` is still zeros.
- **String ids** for what is referred to. They read well in a diff and are what code asks for.
- **Mistakes are errors.** Files are written by agents and tools, which need to hear of a misspelt field, while a skipped one costs an evening.
- **Nested scenes merge fields**: the outer file changes a field of a component and the rest follows the inner file.
- **A main scene of entities is spawned before the game's setup**, so that the setup can look its entities up and has the last word.

## Alternatives

- **A new extension**: every tool, filter and export rule would have to learn it, for a kind that replaces the old one.
- **Attributes on fields** as `[Export]` on nodes: more to write on types that are nothing but data.
- **Saving nested scenes as references**: a world does not know which entities came from which file. Tools that need it can edit the JSON.

## Consequences

- A new engine component needs `[Component]` and sensible defaults; `EntitySceneTests` goes through all that have it.
- The resources of a scene stay in memory after it is unloaded, because handles in components keep them (`ResourceHandle.Release`).

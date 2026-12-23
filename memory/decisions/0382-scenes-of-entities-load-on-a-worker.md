# ADR 0382 — Scenes of entities load on a worker

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/assets/entity-scenes.md

## Context

`ChangeSceneToFileAsync` was for scenes of nodes. A game of systems read its start scene on the main thread, so its window stayed black until that was done, and had no way to show a loading screen between levels.

## Decision

- **`SceneLoad` loads both kinds.** The worker reads the `EntityScene`, which makes its prefab, meshes and materials, and decodes the images. The main thread spawns it in one step, and then come the same warm-up frames.
- **The game's setup runs when the start scene is there**, between spawning it and the first system. It could rely on finding the entities before, and still can.
- **A system asks for the loading screen** with `NextScene.WithLoadingScreen`. The document and the title are the project's.

## Alternatives

- **The setup before the load, and an event when the scene is there**: every game of systems would have to be split in two for a wait that the setup has no use for.
- **Always load on a worker**: a small scene would then come frames later than a system asked for it, and tests and replays would see the difference.

## Consequences

- Nothing of a game runs while its start scene loads: it has no systems yet.
- There is no `ISceneLoadable` for entities. A system that builds a world has to report its progress by itself, with a `LoadingScreen` of its own.

# ADR 0380 — One current scene, of nodes or of entities

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/assets/entity-scenes.md

## Context

A scene of entities could only be a project's start scene (ADR 0354), and only `GameSession` knew it. A game could not go from one level to another, and one that is ported scene by scene, as the Demo is (#377), could not mix both kinds.

## Decision

- **`SceneTree` has one current scene, whatever it is of.** `ChangeSceneToFile` looks at the file. The new scene replaces the old one in the same place of the frame, whichever kinds the two are.
- **A scene takes away what it brought**: its entities, what is attached to them, and its environment while that is still the world's. Everything else in the world belongs to the game.
- **Systems use a resource**, `NextScene`, as they do to pause and to quit. They have no tree.
- **`SceneEntities` is always there**, empty in a scene of nodes, so a system that asks for it runs in every scene.

## Alternatives

- **Clear the world at a change**: it takes the player and the score with it, and the entities that stand for autoload nodes.
- **A mark on every entity that is spawned while a scene runs**: closer to nodes, where a scene owns what is below it, but a cost at each spawn and a rule that cannot be seen in the code. `Parent` says the same where it is wanted.

## Consequences

- Systems have to clean up what they spawn beside the scene, or attach it.
- Reading on a worker, behind a loading screen, came with [ADR 0382](0382-scenes-of-entities-load-on-a-worker.md).

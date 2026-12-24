# ADR 0373 — Systems see actions and cast rays

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/engine/ecs.md#input

## Context

The Demo's walking scene shoves the character that is clicked. Its node did that in `OnUnhandledInput` with a camera and `GetWorld3D()`. A system had `InputState`, which also counts clicks that a UI took, and neither the camera in use nor the physics. Seven other nodes of the Demo take clicks in the same way.

## Decision

- **`ActionInput` is an event**: an action of the input map was pressed or released, with the place of the mouse. `SceneTree.PushInput` sends it after the UI and the nodes, if none of them took the input and the tree is not paused.
- **Systems get actions, not devices.** An `InputEvent` is a class that the engine uses again for the next one, so it cannot wait for a system without a copy. The action is what a game means, and the player can rebind it.
- **The queries of the root's physics are world resources**, the same `PhysicsDirectSpaceState3D` and `2D` that nodes use. They are there in a game without physics too, where they hit nothing.
- **`SceneView` is a world resource** with the ray under a place in the window, as `CanvasView` has it for the canvas. It takes the camera of an entity or of a node, whichever is used.
- **`EntityScene.FromWorld` takes what `Spawn` gave**, so a level built in code keeps its models as references (ADR 0357).

## Alternatives

- **Copies of all `InputEvent`s as events**: garbage for each mouse move, and every system would match bindings again.
- **A flag in `InputState` that the UI took a press**: polled state has no place for two clicks in one frame, nor for where each was.
- **`PhysicsSpace3D` as the resource**: it exists only once something has a body.

## Consequences

- A button without an action cannot be read as an event. Mouse motion, the wheel and typed text have no event yet; nothing ported so far needs them.
- `ResMut` for queries keeps two systems from asking at once. Rays from many threads stay the engine's own.

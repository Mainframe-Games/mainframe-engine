# Input

Input from the window travels through the scene tree as `InputEvent`s: the UI sees an event first, then nodes get it
in `OnInput` and `OnUnhandledInput`. Games name their controls as actions in `project.mfproj` and ask
`Input.IsActionPressed("jump")`, so keyboard, mouse and gamepad bindings can change without touching code. Cameras are
nodes (`Camera3D`, `Camera2D`) and are described on the same page.

## Pages

| Page | What it covers |
|---|---|
| [Cameras and input](cameras-and-input.md) | Camera nodes and their maths, input events, actions and the input map |
| [Seeded runs and input replay](input-replay.md) | `--seed` and `GameRandom`, recording input to `.mfinput` files and replaying them, screenshots at chosen frames |

## Planned

Proposals for work that is not built yet, or that records how a shipped feature was designed.

- [Gamepad haptics and input glyphs](../proposals/input-haptics-and-glyphs.md): rumble and button prompts that match the player's device
- [Accessibility](../proposals/accessibility.md): input assists, UI scale, colour vision and captions

## Related

- [Game UI](../ui/game-ui.md): how the UI takes input before nodes do

# Edit mode

**Status:** 🚧 step IE1 of the [in-game editor](../proposals/in-game-editor.md) is in `2.0`: look around, play, step and select. Changing values comes with IE2
([ADR 0317](../../memory/decisions/0317-in-game-editor.md), [ADR 0440](../../memory/decisions/0440-edit-mode-holds-the-game.md))

## Purpose

Press **F9** in a Debug build of any game: the camera comes loose, the game holds still, and a click selects what is under the mouse. F9 again gives the game back as it was. No code in the game is needed.

It is for looking at a scene and saying what should change. Frame times and other numbers are in the [developer overlay](dev-overlay.md) (F12), which draws above edit mode and works in it.
A program that wants to look at entities uses the [debug link](debug-link.md).

## Keys

| Key | Does |
|---|---|
| F9 (`Engine.EditModeKey`), Ctrl+Shift+E, or the button in the F12 overlay | open and close |
| Right mouse button, held | look around |
| Wheel | the flying speed |
| W A S D, Q (down), E (up), with the right button held | fly; Shift is four times as fast |
| Left click | select. Again in the same place: what that is attached to, and so on up |
| Space | play or hold the game |
| `.` | one fixed step |
| F | look at the selection from as far as shows all of it |
| Esc | leave a text field, then deselect, then close |

The bar has buttons for the same, and for the speed of the game's time (1/16 to 4 times).

## What happens to the game

- **It gets no input**, held or playing: neither keys, mouse nor gamepad. Keys that were down when edit mode opened are let go. Input from a replay or from `mfe debug input.send` still reaches it.
- **Its time stands still** until it is played, by [holding](debug-link.md#holding) and not by `SceneTree.Paused`, which belongs to the game: a pause menu does not open.
- **Its cameras are not touched.** The root viewport draws with `SceneViewport.CameraOverride` meanwhile, without the depth of field and other settings of the game's camera.
- **Its screens are hidden**, and its panels in the world stay visible but take no input.
- **Closing gives back** the camera, the time scale, the mouse mode, and the hold if there was one. Where things moved while it played, they stay.

While a scene loads, or in a game without UI (`EngineOptions.EnableUi`), the key does nothing.

## The list of entities

On the left are the entities of the world: those of the scene by their names and in the order of its file, then those that systems spawned, by number. What is attached to an entity unfolds under it.
Beside the name is the component that says most about it: one of the game's own, else a mesh, a body or a camera.

The filter finds a part of a name or of a component's name (`PointLight`), and then lists every match without the tree. At most 20,000 rows are listed; the line below says how many are left. The list is made
again at most twice a second while entities come and go.

The box around the selection holds its meshes and those of everything attached to it. An entity without a mesh gets a cross.

## Release builds

Edit mode is in `MainframeEngine.DevTools`, which only Debug builds of a game reference, with its document embedded. A Release build or an export has no code and no file of it; `just template-smoke` checks that.
`-p:MainframeDevTools=true` puts it in a Release build.

## Cost

Closed, it costs a key check: nothing is made before it is first opened. Open with nothing changing, a frame allocates nothing.

## Code

| Type | File | Does |
|---|---|---|
| `EditMode` | [EditMode.cs](../../MainframeEngine.DevTools/EditMode/EditMode.cs) | Opens, closes, takes the input, picks |
| `EditCamera` | [EditCamera.cs](../../MainframeEngine.DevTools/EditMode/EditCamera.cs) | The camera that flies |
| `EntityList` | [EntityList.cs](../../MainframeEngine.DevTools/EditMode/EntityList.cs) | The rows of the list, without its document |
| `EditPanels` | [EditPanels.cs](../../MainframeEngine.DevTools/EditMode/EditPanels.cs) | The document, `edit.rml` and `edit.rcss` |
| `EntityBox` | [EntityBox.cs](../../MainframeEngine.DevTools/EditMode/EntityBox.cs) | The box around the selection |
| `EditModeLink`, `IEngineTool` | [EditModeLink.cs](../../MainframeEngine/Src/Debugging/EditMode/EditModeLink.cs) | How the engine finds it |

## Tests

`EditModeTests` (unit) and `EditModeRenderTests`, which clicks a box in a drawn scene.

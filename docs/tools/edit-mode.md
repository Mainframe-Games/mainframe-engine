# Edit mode

**Status:** 🚧 steps IE1, IE2, IE3 and IE5 of the [in-game editor](../proposals/in-game-editor.md) are in `2.0`: look around, play, select, change components, and move things by handles. Copying, deleting and saving come with IE4
([ADR 0317](../../memory/decisions/0317-in-game-editor.md), [ADR 0450](../../memory/decisions/0450-edit-mode-holds-the-game.md))

## Purpose

Press **F9** in a Debug build of any game: the camera comes loose, the game holds still, and a click selects what is under the mouse. F9 again gives the game back as it was. No code in the game is needed.

It is for looking at a scene and trying what should change. Nothing is saved yet: what was changed is gone when the scene loads again. Frame times and other numbers are in the [developer overlay](dev-overlay.md) (F12), which draws above edit mode and works in it.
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
| W, E, R | handles that move, turn, scale |
| X | handles along the world's axes or the entity's own |
| Ctrl, held during a drag | in steps, or without them when **Snap** is on |
| Ctrl+Z, Ctrl+Shift+Z or Ctrl+Y (Cmd on a Mac) | undo and redo |
| Esc | put back what is being dragged, leave a text field, then deselect, then close |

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

## Components

On the right are the components of the selection, each with its fields. The game's own components are there too, without any code for it. What the game changes while it plays is shown ten times a second.

| Value | How it is changed |
|---|---|
| Number, vector | drag it sideways, with Shift for a tenth and Ctrl for ten times the speed; or click it and type. Tab goes to the next one, Enter or a click elsewhere takes it, Esc does not |
| Rotation | the same, in degrees around X, Y and Z |
| `bool` | click |
| Enum | click to list its values, then click one; of a `[Flags]` enum each is on or off |
| Colour | click to open its hue, saturation, value and hex digits |
| Text | click and type |
| Entity | shown by name; click to select it |
| Resource, such as a mesh | opens to its exported properties, which change for everybody who uses it |
| Anything else | shown, not changed |

- **`[Export(Range = "0,1")]`** on a field limits what can be set, and a drag of 300 points goes from one end to the other.
- **A material** says how many meshes share it. **Make unique** gives this mesh a copy of its own, and what is changed after that is seen on this mesh only.
- **Add** lists the components that a scene file can hold; type a part of the name and press Enter. **Remove** takes one away.
- **Undo** goes back one change at a time. A whole drag is one change. A change to an entity that is gone is passed over.
- Components that the engine works out itself, or that files do not hold, can be opened but not changed.

A change is an ordinary write to the component, so systems that ask for what has changed see it in the same frame. Something that writes the same field each frame, such as an animation, wins while the game plays.

## Handles

What is selected has handles, always on top and as large from far away as from near by:

- **Move:** an arrow goes along its axis, a square along two, and the circle in the middle across the view.
- **Turn:** a circle for each axis. The drag goes along the circle from where it was taken hold of, and on past a whole turn.
- **Scale:** a box for each axis, along the entity's own, and the one in the middle for all three.

**Snap** goes in steps of 0.25 m, 15 degrees and a tenth of the size, counted from where the drag began. What is attached to something else is moved in the world, whatever its parent's place, and a whole drag is one change to undo.

A handle writes one field of the `LocalTransform`, as typing it does. A body goes where it is dragged also while the game plays, and does not gather speed meanwhile.

Lights, cameras and sounds have **icons**, because there is nothing else to see of them. A click on one selects it, before what is behind it. The selected one shows how far it reaches or what it sees.
Icons go up to 300 m from the camera, and the **Icons** button hides them.

2D entities have no handles.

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
| `Inspector` | [Inspector.cs](../../MainframeEngine.DevTools/EditMode/Inspector.cs) | The rows of the components, dragging and typing, without its document |
| `Slot` and its kinds | [Slot.cs](../../MainframeEngine.DevTools/EditMode/Slot.cs) | One value that can be read and set: a field, a property of a resource, a part of a colour |
| `Numbers` | [Numbers.cs](../../MainframeEngine.DevTools/EditMode/Numbers.cs) | Vectors, rotations and number types as numbers |
| `ComponentSwitch` | [ComponentSwitch.cs](../../MainframeEngine.DevTools/EditMode/ComponentSwitch.cs) | Adding and removing a component, and undoing that |
| `EditHistory` | [EditHistory.cs](../../MainframeEngine.DevTools/EditMode/EditHistory.cs) | Undo and redo |
| `TransformHandles` | [TransformHandles.cs](../../MainframeEngine.DevTools/EditMode/TransformHandles.cs) | The handles: where they are, what a drag does, drawing them |
| `HandleView` | [HandleView.cs](../../MainframeEngine.DevTools/EditMode/HandleView.cs) | From the world to the window and back |
| `EntityIcons` | [EntityIcons.cs](../../MainframeEngine.DevTools/EditMode/EntityIcons.cs) | Signs of lights, cameras and sounds, and their shapes |
| `EntityBox` | [EntityBox.cs](../../MainframeEngine.DevTools/EditMode/EntityBox.cs) | The box around the selection |
| `EditModeLink`, `IEngineTool` | [EditModeLink.cs](../../MainframeEngine/Src/Debugging/EditMode/EditModeLink.cs) | How the engine finds it |

## Tests

`EditModeTests`, `InspectorTests` and `TransformHandlesTests` (unit), and `EditModeRenderTests`, which clicks a box in a drawn scene.

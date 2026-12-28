# Edit mode

**Status:** ✅ all steps of the [in-game editor](../proposals/in-game-editor.md) are built, since 2.0: look around, play, select, change components, move things by handles, copy, delete, and keep or revert what was changed
([ADR 0317](../../memory/decisions/0317-in-game-editor.md), [ADR 0450](../../memory/decisions/0450-edit-mode-holds-the-game.md), [ADR 0451](../../memory/decisions/0451-kept-edits-are-put-into-the-source-file.md))

## Purpose

Press **F9** in a Debug build of any game: the camera comes loose, the game holds still, and a click selects what is under the mouse. F9 again gives the game back as it was. No code in the game is needed.

It is for looking at a scene and trying what should change. Nothing is written until you [keep it](#keeping-changes). Frame times and other numbers are in the [developer overlay](dev-overlay.md) (F12), which draws above edit mode and works in it.
A program that wants to look at entities uses the [debug link](debug-link.md).

The **Studio** button, in a game that has it, goes over to the [music editor](../audio/daw.md).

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
| Ctrl+C, Ctrl+V, Ctrl+D (Cmd on a Mac) | copy, paste, both at once |
| Delete or Backspace | delete |
| Esc | put back what is being dragged, leave a text field, close the list of changes, then deselect, then close |

The bar has buttons for the same, and for the speed of the game's time (1/16 to 4 times). Rest the mouse on one to read what it does.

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
| List of resources, such as the steps of a recipe | opens to them; they are not added or taken away here |
| Anything else | shown, not changed |

- **`[Export(Range = "0,1")]`** on a field limits what can be set, and a drag of 300 points goes from one end to the other.
- **A material** says how many meshes share it. **Make unique** gives this mesh a copy of its own, and what is changed after that is seen on this mesh only.
- **Add** lists the components that a scene file can hold; type a part of the name and press Enter. **Remove** takes one away.
- **Undo** goes back one change at a time. A whole drag is one change. A change to an entity that is gone is passed over.
- Components that the engine works out itself, or that files do not hold, can be opened but not changed.

A change is an ordinary write to the component, so systems that ask for what has changed see it in the same frame. Something that writes the same field each frame, such as an animation, wins while the game plays.

## Terrain recipes

Select a terrain that [`mfe terrain generate`](../worlds/terrain-generation.md#mfe-terrain) made, and its recipe is listed under the components: the seed, the steps and the surfaces, each with its numbers. Change them as any other value.

![The recipe of a terrain, with its first step open](../images/terrain-generation/edit-mode.jpg)

- **While you drag** a number, the terrain is made with a quarter of the points along each side. When you let go, all of it is made. That takes as long as `mfe terrain generate`: a few seconds for 1 km, and the row **Terrain** says how far it is.
  The game can be played meanwhile; plants come with the full terrain.
- **Undo and revert** bring back the terrain that was there.
- **Keep** writes the recipe, and then the layers of the terrain, as soon as all of it is made. You can go back to the game before that, and a game that ends finishes it first.
- **What you sculpted or painted by hand is safe:** such a terrain is not made again, and the row says why.
- `River`s that the game made from `TerrainData.Rivers`, and what stands on the ground, stay where they are until the scene loads again.

The recipe is found by its place: `alps.mfres` beside `alps.terrain/`. For a [world of tiles](../worlds/terrain-worlds.md) change the file and run `mfe terrain generate`.

## Handles

What is selected has handles, always on top and as large from far away as from near by:

- **Move:** an arrow goes along its axis, a square along two, and the circle in the middle across the view.
- **Turn:** a circle for each axis. The drag goes along the circle from where it was taken hold of, and on past a whole turn.
- **Scale:** a box for each axis, along the entity's own, and the one in the middle for all three. The box goes with the mouse, and back to its place when it is let go.

**Snap** goes in steps of 0.25 m, 15 degrees and a tenth of the size, counted from where the drag began. What is attached to something else is moved in the world, whatever its parent's place, and a whole drag is one change to undo.

A handle writes one field of the `LocalTransform`, as typing it does. A body goes where it is dragged also while the game plays, and does not gather speed meanwhile.

Lights, cameras and sounds have **icons**, because there is nothing else to see of them. A click on one selects it, before what is behind it. The selected one shows how far it reaches or what it sees.
Icons go up to 300 m from the camera, and the **Icons** button hides them.

2D entities have no handles.

## Copy, paste, delete

These act on the selection with everything attached to it.

- **A paste** stands beside the original, attached to the same entity, and is selected. It is called `crate 2` after `crate`. It has the values that the original has now; what the engine keeps about it, such as its body in the
  physics, is made anew. Entities that refer to each other within the copy refer to the copies.
- **A deletion** can be undone like everything else, and brings back the same entity: what refers to it is right again.

## Keeping changes

Changes are tried out first: they stay while you play, and no file has them. **Changes** on the bar shows the list, with what each value was and is. A material or mesh without a file of its own is listed under the entity on which you changed it. While edit mode is closed, a line in the corner of the game says how many there are.

Click a row to choose between keep and revert. Then:

| Button | Does |
|---|---|
| Keep selected | writes the rows that say keep, and reverts the others |
| Keep all, Revert all | what they say |
| Not now | closes the list |

A row that says **game moved on** has a value that the game has changed since; reverting takes that back too. What is kept is always the value that you set, not where something has fallen to since.

**What is written.** Only the values that you changed, in the source files of the project:

| Change | Goes into |
|---|---|
| A field, a component, a paste or a deletion of an entity of the level | the level's `.mfscene` |
| The same on a part of a scene or model in the level | the `overrides` there. The part needs an id |
| A property of a material, mesh or other resource | the file that has it: a scene, or its own `.mfres` |
| **Make unique** | a new resource in the scene |

[Hot reload](../assets/hot-reload.md) then brings the running game in line. A pasted entity is the one of the file from then on.

**What no file can hold** goes into `edits/<scene>-<time>.mfedits.json` beside `Assets/`, and onto the clipboard: changes on what the game makes in code, on scenes that it spawned beside the level, and on a part that is taken out of
another scene. Each entry names the entity, the field, both values and the reason, so that you or an agent can change the code. These changes stay in the running game until the scene loads again.

**Closing the game** with changes left shows the list first. **Not now** closes it, and so does closing it once more; all that is left is then written to such a file, so nothing is lost. A run that ends by itself (`--frames`, `run.quit`) does not
ask and writes that file as well.

When a file cannot be written, the list says why and stays as it is.

Limits: the undo history ends when changes are kept or reverted. A file that has an older version of a component is refused; save it with this version first.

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
| `EntityCopy` | [EntityCopy.cs](../../MainframeEngine.DevTools/EditMode/EntityCopy.cs) | An entity with what is attached, as values: to paste, to bring back, to write |
| `EntitySwitch` | [EntitySwitch.cs](../../MainframeEngine.DevTools/EditMode/EntitySwitch.cs) | Takes an entity out of the game and puts it back |
| `ChangeReview` | [ChangeReview.cs](../../MainframeEngine.DevTools/EditMode/ChangeReview.cs) | The list of changes: writes some, reverts the rest |
| `PendingChange` and its kinds | [PendingChanges.cs](../../MainframeEngine.DevTools/EditMode/PendingChanges.cs) | The rows, worked out from the history |
| `FilePlace`, `ResourceFiles` | [FilePlace.cs](../../MainframeEngine.DevTools/EditMode/FilePlace.cs) | Where the files have an entity or a resource |
| `EditedFile` | [EditedFile.cs](../../MainframeEngine.DevTools/EditMode/EditedFile.cs) | A scene or resource file with changes put into it |
| `EditsFile` | [EditsFile.cs](../../MainframeEngine.DevTools/EditMode/EditsFile.cs) | The `.mfedits.json` |
| `TransformHandles` | [TransformHandles.cs](../../MainframeEngine.DevTools/EditMode/TransformHandles.cs) | The handles: where they are, what a drag does, drawing them |
| `HandleView` | [HandleView.cs](../../MainframeEngine.DevTools/EditMode/HandleView.cs) | From the world to the window and back |
| `RecipePreview` | [RecipePreview.cs](../../MainframeEngine.DevTools/EditMode/RecipePreview.cs) | Makes a terrain again while its recipe is changed, and writes it |
| `EntityIcons` | [EntityIcons.cs](../../MainframeEngine.DevTools/EditMode/EntityIcons.cs) | Signs of lights, cameras and sounds, and their shapes |
| `EntityBox` | [EntityBox.cs](../../MainframeEngine.DevTools/EditMode/EntityBox.cs) | The box around the selection |
| `EditModeLink`, `IEngineTool` | [EditModeLink.cs](../../MainframeEngine/Src/Debugging/EditMode/EditModeLink.cs) | How the engine finds it |

## Tests

`EditModeTests`, `InspectorTests`, `TransformHandlesTests`, `EntityCopyTests`, `ChangeReviewTests` and `RecipePreviewTests` (unit), and `EditModeRenderTests`, which clicks a box in a drawn scene.

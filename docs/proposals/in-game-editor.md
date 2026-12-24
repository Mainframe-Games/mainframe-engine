# Proposal: In-game editor (inspect and tweak a running game)

**Status:** approved direction (2026-12-21). The owner asked for it and settled the points in
[Decisions](#decisions-for-the-owner) marked with a date; the rest are open. Each phase lands as its own PR.
**Milestone:** [In-game editor](https://github.com/Mainframe-Games/mainframe-engine/milestone/13), issues #411–#415,
one per phase.
**Related:** [Developer overlay](../tools/dev-overlay.md), [Gizmos](../rendering/gizmos.md), [Game UI](../ui/game-ui.md),
[Editor phase-out](editor-phase-out.md) (ADR 0291),
[ECS migration](ecs-migration.md), [Remove ImGui](remove-imgui.md)
(ADR 0115), [ADR 0317](../../memory/decisions/0317-in-game-editor.md).

## Changes while building

Built on the entities of 2.0, not on nodes ([ADR 0450](../../memory/decisions/0450-edit-mode-holds-the-game.md)). Where the text below differs, this goes:

- What is there is described in [Edit mode](../tools/edit-mode.md). It is part of `MainframeEngine.DevTools`, not an assembly `MainframeEngine.InGameEditor`, and its document is embedded.
- The game is held (`SceneTree.Hold`), not paused; the key is `Engine.EditModeKey`; the tests are `EditModeTests` and `EditModeRenderTests`.
- There is no `IInspectorSource` and no source of nodes. The inspector (IE2) lists an entity's components, with what was planned for IE5.
- A colour opens to rows for hue, saturation, value and hex digits, not to a picker square: they drag and type like every other number.
- Text and numbers are typed into plain elements that `Inspector` keeps the text of, not into RmlUi inputs, so all of it is tested without a document.
- The handles are written anew on entities and tested through `EditMode` with real mouse events, not ported from the old editor. Icons are drawn as lines, so there are no SVG files. The render test looks for their colours and has no golden image.
- Keeping (IE4) puts the changed values into the source file as JSON, and hot reload (#431) brings the game in line ([ADR 0451](../../memory/decisions/0451-kept-edits-are-put-into-the-source-file.md)). The list says "keep" or "revert" on each row; there is no
  separate Changes panel. The patch file names entities, not the source file and line that made them. The tests are `ChangeReviewTests`.
- Keys W, E and R are for flying only while the right mouse button is held, so they are free for the gizmos (IE3).

## Summary and recommendation

Build a small editor into the engine package that a developer opens over a running game with one key: a free-fly scene
camera, click to select, an inspector that edits values live (transforms, numbers, colours, materials), and
move/rotate/scale gizmos. It ships in the `MainframeEngine` NuGet package as its own assembly that only Debug builds
reference, so release and exported builds contain none of it.

**Two modes (owner, 2026-12-21):** this **edit mode** is for editing environments and level design: placing and
nudging objects, lights, materials and the look of a scene. Gameplay tuning (the player's jump height, speed) and
diagnostics belong to the separate F12 **debug mode**, which runs in play and gets fleshed out later (2.0). The two
stay separate tools.

- **UI: RmlUi, not Dear ImGui.** RmlUi already draws the F12 overlay, game menus and the whole old editor (inspector
  included). Adding ImGui would bring back the second UI stack ADR 0115 removed. The cost of RmlUi is that the dense
  widgets (drag-to-scrub numbers, vector rows, colour picker, tree view) have to be built once as RML templates, which
  the old editor already did and we can copy.
- **Not a scene editor.** It is a live inspector for the "run it, look, nudge a number" loop. Edits are live; a
  Changes panel lists them so they can be copied as a patch for an agent or written back to an `.mfscene`. This keeps
  the [Editor phase-out](editor-phase-out.md) non-goal ("no replacement scene editor") intact in spirit.
- **Built over a data source seam,** so the same inspector lists a node's `[Export]` properties today and an entity's
  components once the ECS lands.
- **The separate editor repo** stays on its phase-out path: copy its transform gizmo, field widgets and styles into the
  engine now, then archive it at Phase 4 as already planned.

## Problem

Today, to see why something looks or feels wrong in a running game a developer has the F12 overlay (numbers, no
objects), logs, and code. There is no way to fly the camera away from the player, click an object, see its values and
change them without editing code or JSON and restarting. The old editor did this, but its Game mode is frozen
(ADR 0291) and it is a separate install with its own release. The owner builds with agents now, so the tool that
matters is the one that lets a person look at the result and say precisely what to change.

## Goals

- One key (default **F9**, configurable) toggles editor mode over any running game, `GameHost` games included, with no
  code in the game.
- Free-fly camera that does not touch the game's cameras; the game keeps running or pauses (Space), and steps one
  physics frame at a time (`.`).
- Click to select what is under the cursor; hierarchy panel to select what cannot be clicked (lights, empties).
- Inspector edits values live: transforms, numbers, bools, enums, colours, vectors, strings, and the material on a mesh.
- Translate, rotate and scale gizmos with local/world space and snapping.
- Undo/redo of inspector and gizmo edits.
- Compiled out of release builds: no assembly, no types, no hotkey in an exported game.
- Closed, it costs nothing: no layer, no per-frame work beyond one key check, allocation gate untouched.
- Copy and paste a selected object (Cmd+C / Cmd+V on macOS, Ctrl+C / Ctrl+V elsewhere): the copy lands next to the
  original under the same parent, selected and ready to move, and is listed in the keep/revert review like any other
  edit (owner, 2026-12-21).
- Delete a selected object (Delete / Backspace). It disappears from the running game at once and is listed in the
  keep/revert review, where reverting brings it back (owner, 2026-12-21).
- Survives the ECS migration without a rewrite: the inspector lists an entity's components.

## Non-goals

- Authoring whole scenes, prefabs or projects (create, reparent, save as). Scenes stay code-built or `.mfscene` JSON.
- Terrain, tile, foliage or animation editing panels.
- Hot-reloading game code (the editor's `GameAssemblyLoader` path is not used).
- A second UI library.
- Bringing new models or assets into a scene (drag-in, asset browser). The editor tweaks scenes from what is already
  in them (owner, 2026-12-21: not yet).
- Gameplay tuning and diagnostics (jump height, speed, the profiler, the overlay's panels). They stay in the F12 debug
  mode, which still works while edit mode is open and draws above it; the editor does not embed them.
- Shipping in exported games, even behind a flag (see [Decisions](#decisions-for-the-owner) for a "dev build" preset).

## UI library: RmlUi or Dear ImGui

**Recommendation: RmlUi.** The trade-off, honestly:

| | RmlUi (have it) | Dear ImGui (would add) |
|---|---|---|
| Already in the engine | Yes: `mfrmlui` shim, `VulkanUiRenderer`, data binding, dp scaling, hot reload of `.rml`/`.rcss` | No. ImGui.NET + native `cimgui` were removed in ADR 0115 along with their own renderer, shaders and input hooks |
| Dense inspector widgets | Not built in. Need RML templates + C# handlers for: drag-number field, Vector3/colour rows, colour picker, collapsible tree. The old editor already has these in RmlUi | Built in (`DragFloat3`, `ColorEdit4`, `TreeNode`, tables) |
| Writing a new panel | More code: RML + bindings + handlers | Very fast: immediate mode, a few lines per field |
| Look | Matches the dev overlay and our widget library | Its own look, a second style to keep |
| Per-frame cost | Retained DOM: rebuilding the inspector on selection change allocates, values refresh by `Dirty` at 10 Hz; cheap once built | Rebuilds every frame by design; cheap, but its own vertex buffers and draw path |
| NativeAOT, trimming, macOS | Already clean in CI | Native interop to re-verify on every platform |
| Dependencies | None new (owner prefers owning code) | Two packages and a native library back |

The deciding points: the engine already proved RmlUi can carry a full editor inspector, and re-adding ImGui undoes a
finished cleanup for a debug tool. The real cost of RmlUi is writing about six reusable field templates once; after
that, a new field type is a template plus a few lines. If the field widgets turn out painful in Phase 2, that is the
point to revisit, not before.

## Design

### Packaging and compiling out

- New project `MainframeEngine.InGameEditor` (namespace `MainframeEngine.InGameEditor`), packed into the existing
  `MainframeEngine` package as a second assembly with its RML/RCSS under `Assets/UI/editor/`.
- `build/MainframeGame.props` references it only when `'$(Configuration)' == 'Debug'` or `MainframeInGameEditor=true`,
  and defines `MAINFRAME_INGAME_EDITOR`. The game's source generator emits one registration line under that define
  (`InGameEditor.Install(host)`), so a Release build has no reference, no types and no assets. `mf-export` publishes
  Release, so exports never carry it.
- The engine core keeps only **seams** with no editor policy: an `IEngineTool` registration on `Engine`/`GameHost`,
  object-ID picking, `SceneViewport.CameraOverride`, `SceneTree.Paused`/`TimeScale`, the gizmo draw lists and
  `TypeRegistry`/`ExportPropertyInfo`. All already exist.
- `Engine`-subclass users (tests, the Music and Video apps) call `InGameEditor.Install(engine)` themselves.

This reverses two items in the phase-out's [The engine afterwards](editor-phase-out.md#the-engine-afterwards) table:
`SceneViewport.CameraOverride` and object-ID picking stay (its open question on picking is answered: keep).

### Entering and leaving

| Key | Action |
|---|---|
| F9 (`Engine.InGameEditorKey`) | Toggle editor mode. Also a button on the F12 overlay |
| Space | Pause / resume (`SceneTree.Paused`) |
| `.` | Step one physics tick while paused |
| Right mouse + WASD/QE, wheel for speed | Fly (Shift faster) |
| F | Frame the selection |
| W / E / R | Translate / rotate / scale gizmo; X toggles local/world; hold Ctrl to snap |
| Ctrl+Z / Ctrl+Shift+Z | Undo / redo |
| Esc | Deselect, then leave |

- **Two separate switches.** Edit mode (who gets input and which camera draws) and play/pause (whether game time
  runs) are independent. In edit mode the game never receives input; it can still run, so NPCs keep walking while you
  fly around and watch.
- **Entering edit mode** pauses the game by default (a setting). The toolbar's Play, Pause and Step buttons (Space,
  `.`) then run or stop the game without leaving edit mode or giving it input. An editor `UiLayer` at
  `int.MaxValue - 1` (below the dev overlay) takes all input first.
- **The fly camera** is a `PerspectiveCamera` set as `SceneViewport.CameraOverride`; it starts at the game camera's
  pose and FOV. The editor's own node runs with `ProcessMode.Always`, so it works while the game is paused.
- **Leaving edit mode** (F9 again) goes back to play mode: the game camera and input come back and the game runs.
  Edits stay applied, so they can be play-tested; going back into edit mode finds them still listed as unsaved.
- **macOS:** F-keys need Fn on many keyboards, so a second default chord, Ctrl+Shift+E, is bound too.

### Selecting

- Click: `RenderServer.RequestPick(x, y)` on the root viewport, read next frame; a hit selects `PickResult.Node`.
  Click again on the same pixel cycles to the parent (useful for imported models).
- Things without pixels (lights, cameras, audio, `Node3D` empties) are selected from the hierarchy panel, and drawn as
  icons in `OverlayGizmos`, reusing the old editor's light/camera/audio SVG icons and shapes.
- Selection is shown with an outline box (`GizmoDrawList.Box` edges, AABB of the selection) and a hierarchy highlight.

### Panels

A left column (hierarchy) and a right column (inspector), both resizable, collapsible, `UiScaleMode.Project`, text 13
dp (denser than the overlay's 17 dp).

- **Hierarchy**: the tree under `Tree.Root` (autoloads included), lazy-expanded, filtered by name or type. Rows are
  recycled (`BindList`), so a 50k-node scene does not build 50k elements.
- **Inspector**: one section per type in the selection's hierarchy (`Node3D`, `MeshInstance3D`, the game's own node),
  grouped by `[ExportGroup]`, from `TypeRegistry`. Values refresh at 10 Hz while visible; the field being edited is not
  overwritten.
- **Resources inline**: a `Material` (or any `Resource` property) expands in place. Materials are usually shared, so
  the header shows "shared by N" and a **Make unique** button (`Resource.Duplicate`) before an edit that should touch
  only this mesh.
- **Changes**: every unsaved edit, as `path · property: old → new`. Each row can be reverted on its own; the
  toolbar's Review changes button opens the review step below.
- **Toolbar**: play/pause/step, time scale, gizmo mode, local/world, snap sizes, camera speed.

### Saving or reverting changes

Edits are a sandbox until they are reviewed: they apply live, survive switching between edit and play mode, and
nothing is written to disk until the user keeps them.

- **When the review appears:** on the toolbar's Review changes button, and when the game is quit or the window closed
  with unsaved edits. A small "N unsaved changes" badge shows in play mode so they are not forgotten. Leaving edit mode
  does not force it, so changes can be play-tested first.
- **The review list:** one row per changed property, grouped by object, showing `old → new` and a checkbox. Buttons:
  Keep selected (the rest are reverted), Keep all, Revert all, and Not now.
- **Revert** writes back the value from before the first edit, for the touched properties only. Where the game itself
  changed the value since (an NPC that walked on after being moved), the row says so, because reverting snaps it back.
  A reverted Make unique gives the mesh its shared material again.
- **Keep, for things loaded from files:** a node from an `.mfscene` gets only its touched properties written into
  that scene file; a material or resource from an `.mfres` is written back to that file. The rest of the file is left
  as it was.
- **Keep, for things built in code:** the engine cannot safely edit C#, so kept edits go into a patch file
  (`edits/<scene>-<time>.mfedits.json`: node path, type, property, old and new value, and the creating source file and
  line when known) and onto the clipboard. Telling an agent "apply my editor changes" turns it into code.
- **Undo** (Ctrl+Z) still steps back one edit at a time inside a session; review is about which of the session's
  edits to keep.

### Field widgets

Each is an RML template plus a small C# controller, chosen by value type and `[Export]` hints (`Range`, `Flags`,
`Multiline`, `File`, `NodeType`):

| Widget | For | Notes |
|---|---|---|
| Number | `int`, `float`, `double` | Drag on the label to scrub (Shift fine, Ctrl coarse), click to type; slider when `Range` is set |
| Vector | `Vector2/3/4`, `Vector2I` | Three numbers in a row, X/Y/Z coloured like the gizmo |
| Transform | `Node3D` position, rotation (Euler degrees), scale | Vector rows; a link toggle for uniform scale |
| Colour | `Color` | Swatch + picker (HSV square, hue bar, alpha, hex); edits in sRGB as authored |
| Bool, enum, flags | | Checkbox, select, checkbox list |
| String, path | | Text input; paths read-only in Phase 2 |
| Resource | `Resource` subclasses | Collapsible sub-inspector, "shared by N", Make unique |
| Read-only | anything else, collections | Its `ToString()`, so nothing is hidden |

Writes go through `ExportPropertyInfo.SetValue` (and `TrySetFloat` during a drag, unboxed), so the node's setter runs
exactly as game code would. Every write pushes an undo entry (old value, new value); a drag is one entry.

### Gizmos

Port the old editor's `TransformGizmo` (math, hit-testing and drawing through `GizmoDrawList`, sizes in points ×
`PixelScale`) into `MainframeEngine.InGameEditor`, unchanged in behaviour; its tests come with it. Drawn in
`OverlayGizmos` of the root viewport, so they are always on top and colour-exact after post. Snapping: 0.25 m, 15°,
0.1 scale by default. Dragging a physics body moves its node transform; while the game runs, a `RigidBody3D` is frozen
for the drag and released after.

### Data sources: nodes now, entities later

The inspector does not know about nodes. It reads an `IInspectorSource`:

```csharp
public interface IInspectorSource
{
    string Title { get; }                    // "Player (CharacterBody3D)" or "Entity 1042v3"
    int SectionCount { get; }                // node: one per type; entity: one per component
    InspectorSection GetSection(int index);  // name + fields
}

public abstract class InspectorField
{
    public abstract string Name { get; }
    public abstract Type ValueType { get; }
    public abstract ExportHints Hints { get; }
    public abstract object? Get();                          // boxed path, on refresh only
    public abstract void Set(object? value);
    public virtual bool TryGetFloat(out float v) { v = 0; return false; }
    public virtual bool TrySetFloat(float v) => false;      // unboxed path while scrubbing
}
```

- **Nodes (now):** `NodeInspectorSource` wraps `TypeRegistry` and `ExportPropertyInfo`. The hierarchy source walks
  `Node` children. Picking returns a `Node`.
- **Facades (ECS phases 1–5):** a node that has become a facade is shown as before, plus a read-only "Components"
  section listing its entity's components, so the two views can be compared.
- **Entities (ECS phase 6 on):** `EntityInspectorSource` lists the entity's components, one section each, with fields
  from the ECS generator: it already emits component ids and codecs, and gains a per-field table (name, offset, type,
  hints from `[Export]`-style attributes on component fields). `Set` writes through `World.GetRef<T>(entity)` and bumps
  the column's change tick, so systems and render extraction see the edit like any other write. Add/remove component
  goes through `Commands` (Phase 5 of this proposal). The hierarchy panel becomes an entity list filtered by archetype
  or component, with `Parent`/`Children` shown as a tree. Picking returns the entity the render entity was extracted
  from.
- The ECS proposal's planned "Entities panel" in the F12 overlay is this inspector; it should not be built twice.

### Cost

- Closed: nothing is created. The editor assembly is loaded but idle; one key check per frame. The allocation gate,
  goldens and validation gate are unaffected.
- Open: not under the 0 B gate (it is a tool), but steady state with a static selection should allocate nothing: values
  refresh by `Dirty` at 10 Hz into bound fields, the hierarchy recycles rows. Selection change and panel rebuild may
  allocate.
- Picking adds the object-ID pass only on frames with a pending pick.

## Scenarios

- Given a Debug build of the template game, when the user presses F9, then the fly camera takes over, the game's
  camera nodes are untouched and the player does not move on WASD. Test: `InGameEditorTests.EnterLeaveKeepsGameCamera`.
- Given editor mode, when the user clicks a mesh, then that `MeshInstance3D` is selected and its transform is shown.
  Test: `InGameEditorRenderTests.ClickSelectsMesh` (render test, picks a known pixel).
- Given a selected mesh with a shared material, when the user presses Make unique and changes the albedo colour, then
  only that mesh changes colour. Test: `InspectorTests.MakeUniqueThenEditTouchesOneMesh`.
- Given the translate gizmo on a selected node, when the user drags the X arrow 100 px, then the node moves only along
  X and one undo restores it. Test: ported `TransformGizmoTests` + `InspectorUndoTests.DragIsOneEntry`.
- Given the game paused in the editor, when the user presses `.`, then exactly one physics tick runs. Test:
  `InGameEditorTests.StepRunsOneTick`.
- Given a Release publish of the template game, when the output folder is scanned, then there is no
  `MainframeEngine.InGameEditor.dll`, no `Assets/UI/editor/` and F9 does nothing. Test: `just template-smoke` asserts
  it; also under `template-smoke-aot`.
- Given the editor closed, when the Demo's steady state runs, then it allocates 0 B. Test: the existing allocation gate.
- Given editor mode with a static selection, when 600 frames run, then the editor allocates 0 B. Test:
  `InGameEditorTests.SteadyStateAllocatesNothing`.
- Given edit mode with the game paused, when the user presses Play, then NPCs move and physics steps while the player
  character ignores WASD. Test: `InGameEditorTests.PlayInEditModeBlocksGameInput`.
- Given three edits that were play-tested in play mode, when the user keeps one and reverts two in the review, then the
  kept value is written to its `.mfscene` and the other two properties hold their original values. Test:
  `ChangeReviewTests.KeepOneRevertTwo`.
- Given edits on a code-built node, when the user keeps them, then an `.mfedits.json` lists node path, property, old
  and new value. Test: `ChangeReviewTests.CodeBuiltNodeWritesPatch`.
- (ECS) Given an entity with `LocalTransform` and a game component, when the user edits a field, then a system that
  reads changed `LocalTransform` sees the change in the same frame. Test: `EntityInspectorTests.EditBumpsChangeTick`.

## Task list

- [x] **IE1 (#411): shell.** Project, packaging and Debug-only reference, `IEngineTool`
  seam, F9, pause/step/time scale, fly camera, click-select, selection box, hierarchy panel. Copy the old editor's
  RCSS base.
- [x] **IE2 (#412): inspector.** `IInspectorSource`, node source, the field templates (number scrub, vector, colour picker,
  enum, bool, string, resource), Make unique, undo/redo.
- [x] **IE3 (#413): gizmos.** Port `TransformGizmo` and its tests; local/world; snapping; light/camera/audio icons.
- [x] **IE4 (#414): save or revert.** Copy, paste and delete of objects, Changes panel, unsaved badge, the review list (keep selected, keep all, revert
  all) on demand and on quit, write-back to `.mfscene` and `.mfres` files, and the `.mfedits.json` patch for
  code-built objects.
- [x] **IE5 (#415): ECS.** Facade "Components" section once ECS phase 2 lands; `EntityInspectorSource`, entity list and
  add/remove component once ECS phase 6 lands.

IE1–IE3 deliver the look-and-tweak loop; IE4 adds the save-or-revert review the owner asked for; 5 follows
the ECS schedule.

## The separate editor repo

- Keep the phase-out plan (ADR 0291): Game mode stays frozen; Music and Video still become their own apps.
- Before archiving, copy into the engine: `Viewport/TransformGizmo.cs` (+ `TransformGizmo2D.cs` if 2D games ask) and
  their tests, the inspector's field templates and controllers, the editor RCSS theme, and `Assets/gizmos/*.svg`.
  Copy, not share (ADR 0290's rule for tools).
- Update [Editor phase-out](editor-phase-out.md): the in-game editor covers the "see a scene" and "tweak a value" rows
  of its table; picking and `CameraOverride` stay in the engine.
- Phase 4 (archive `mainframe-editor`) no longer waits on any Game-mode feature this proposal replaces.

## Testing

- Unit: `IInspectorSource` over nodes (fields, groups, hints), undo stack, patch output, field widgets' value parsing.
- Render: click-select, gizmo pixels (ported goldens), editor layer over the Demo (moltenvk + lavapipe goldens).
- Template smoke: Release has no editor assembly or assets; Debug has them.
- Allocation gate: closed (existing) and open with a static selection (new).
- Human: QA script `Tests/QA/in-game-editor.qa` on the Mac, run by the owner.

## Human checklist

- [ ] On the Mac, open the editor over the Demo and the MOTH game, fly around, select, nudge a transform and a material
  colour, and say whether the inspector feels dense and quick enough.
- [ ] Decide whether the scrub-number field feels right before more widgets are built on it.

## Decisions for the owner

- [x] RmlUi for the editor UI rather than bringing back Dear ImGui (owner, 2026-12-21; ADR 0317).
- [ ] Default key: F9 plus Ctrl+Shift+E (F12 stays the overlay, F8 the RmlUi debugger, F10 recording).
- [x] Pause on enter by default: yes (owner, 2026-12-21), with Play, Pause and Step available inside edit mode.
- [ ] Should a "dev build" export preset (Release optimised, editor included) exist for playtests, or is Debug enough?
- [ ] Is "write back to `.mfscene`" (Phase 4) and the .mfedits.json patch for code-built objects the right split, or
  should kept edits also load automatically as overrides on the next Debug run?

- [x] Copy, paste and delete of objects are in; bringing in new models is not, for now (owner, 2026-12-21).
- [x] Edit mode is for environments and level design; gameplay tuning stays in the F12 debug mode (owner, 2026-12-21).

## Open questions

- 2D: should the same editor select and move `Node2D`s on the canvas in Phase 3, or wait for a 2D game to ask?
- Multi-select (box select, edit a field on many nodes at once): later, or Phase 2?
- Networked games: edit only on the host, or block edits while a `MultiplayerApi` session is active?

# Hot reload

Save a file under a game's `Assets/` and the running game shows it: a scene, a model, a material, a texture, a shader, a translation or a song. What the game did meanwhile stays. It works in Debug
builds, with nothing to set up. Release builds and exports do not have the code.

Why it is so: [ADR 0441](../../memory/decisions/0441-a-changed-scene-is-applied-as-a-difference.md).

## Where it lives

| Type | File | Role |
|---|---|---|
| `AssetHotReload` | [AssetHotReload.cs](../../MainframeEngine.DevTools/AssetHotReload.cs) | Watches, copies, and picks what to do with each kind of file |
| `SceneDiff` | [SceneDiff.cs](../../MainframeEngine.DevTools/SceneDiff.cs) | Applies the difference between two versions of a scene to the entities in the world |
| `SpawnedScenes` | [SpawnedScenes.cs](../../MainframeEngine.DevTools/SpawnedScenes.cs) | Knows which entities came from which scene |
| `ModelReload` | [ModelReload.cs](../../MainframeEngine.DevTools/ModelReload.cs) | Gives the objects of a model the content of its new version |
| `ShaderBuilds` | [ShaderBuilds.cs](../../MainframeEngine.DevTools/ShaderBuilds.cs) | Compiles changed surface shaders on a thread of its own |
| `ResourceFiles` | [FilePlace.cs](../../MainframeEngine.DevTools/EditMode/FilePlace.cs) | Remembers which file and key a resource came from, for [edit mode](../tools/edit-mode.md#keeping-changes), which writes the files and has them applied here |
| `DebugLink.Watch` | [DebugLink.cs](../../MainframeEngine/Src/Debugging/Link/DebugLink.cs) | Finds it by name for `GameHost` and `HeadlessHost` |

## What is reloaded

| File | What happens |
|---|---|
| `.mfscene` | [the difference is applied](#scenes) to every copy of the scene in the world |
| `.glb`, `.gltf`, `.fbx`, `.obj`, `.dae` and the `.bin`, `.mtl` beside them | [the model is read again](#models) |
| `.mfres` | the loaded resource keeps its identity and gets the new values |
| `.png`, `.jpg`, `.ktx2`, `.hdr` | the texture is uploaded again |
| `.mfmeta` | the file it belongs to is reloaded with the new import settings |
| `.slang` | [the shader is compiled](#shaders) and its pipelines are built again |
| `.po` | compiled to `.mo` in the game, and all text is looked up again |
| `.mfmusic` | its players change over at their next pass |
| `.rml`, `.rcss`, UI images and fonts | as [game UI](../ui/game-ui.md#development-tools) does |
| any other | copied, and the next load reads it |

A file that nothing has loaded is copied and no more. So is a new one: a scene can refer to it at once.

A file that cannot be read, or a shader that does not compile, changes nothing. The game keeps what it had, the log has a warning that says what is wrong, and the next save tries again. It is a warning and
not an error, so that a file saved half-way does not end a run with `--fail-on error`.

## How a file gets there

A game reads the copy of its files in the build output. In Debug builds the project's assembly names its source folder (`MainframeContentSource`, as in the template), and that is what is watched. When a
file settles, it is copied to the output with its time, so the next build has nothing to copy. One that is the same there already, because the editor wrote both or a build copied it, is not reloaded.

Changes are applied on the main thread, before a frame. A game that is [held](../tools/debug-link.md#holding) or draws on demand gets them as well.

To make sure that they are there, ask:

```sh
mfe debug reload.assets
```

It applies what the watcher has not noticed yet, waits for shaders, and lists each file since the last call with its effect or its error.

The [run report](../tools/run-reports.md#the-report) lists every file under `reloads`, with its frame and tick. A recording made across one does not replay the same.

## Scenes

The old and the new version of the file are compared, and only what is different between them is written to the entities in the world. Move a crate in the file and it moves in the game, while the guard who has
walked away stays where they are.

- A field that is the same in both versions keeps the value that the game gave it.
- A component, an entity or a parent that is new in the file is added. What is gone from the file is removed, an entity with everything attached to it.
- What the game despawned or removed does not come back.
- Entities are matched by `id`. Those without one are matched by their place among entities with the same components under the same parent, so give an `id` to what you are going to edit.
- The `environment` is treated the same way, field by field.
- Every copy that `EntityScene.Spawn` made is brought up to date, in the current scene and beside it, and so are scenes that contain the changed one.

What spawns later has the new version.

## Models

The meshes, skins, skeletons and clips of the old version stay the same objects and get the content of the new one. So whatever shows the model shows its new version, and an animation plays on. Parts are matched by
their path in the file. Parts that are new or gone are handled as in a scene.

## Shaders

With `slangc` on the machine (in `VULKAN_SDK` or `PATH`), a saved surface shader is compiled beside its source, as `mf-shaders` does, and swapped in when it is done. The game runs on meanwhile. A changed module
rebuilds the shaders that import it. Without `slangc`, the game says so once and reloads what another build of the shaders writes.

A material keeps the values it has. A parameter that is new has the default of the shader.

## Limits

- Copies made with `World.Spawn(prefab)`, and not with `EntityScene.Spawn`, keep their components. Their meshes and materials are still updated.
- Collision shapes that were made from a mesh, panoramas of a sky, and compute shaders need a restart.
- A deleted file stays with the running game.
- Files that a build makes, other than shaders and translations, need that build.
- On Linux the system limits how many folders can be watched. The game says when it cannot watch one; `reload.assets` works all the same.
- Code is reloaded in another way: [code reload](../tools/code-reload.md).

## Tests

[`AssetHotReloadTests`](../../Tests/MainframeEngine.Tests/Debugging/AssetHotReloadTests.cs) edits files on disk under a running tree. `build/template-smoke.sh` checks that Release builds and exports have no
`MainframeEngine.DevTools.dll`.

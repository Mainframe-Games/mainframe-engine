# Scene & Resource Serialization

## Purpose

Scenes and shared data are stored as text files with stable UIDs, so they can be loaded, instanced,
diffed in git and edited by the [editor](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/editor.md):

- **`*.mfscene`** — a node tree with property values, nested scene instances with overrides, persistent
  groups and signal connections (`PackedScene`).
  Files with `"format": 3` hold [entities](entity-scenes.md) instead (`EntityScene`).
- **`*.mfres`** — a standalone `Resource` (skies now; materials, meshes, shapes, themes later).

Property access is **source-generated**: `MainframeEngine.Generators` emits a `NodeTypeInfo` (factory,
typed getter/setter delegates, hints, signals, migrations) for every node and resource type, so loading
and saving use no reflection. Decisions: [JSON scenes, no binary bake](../../memory/decisions/0011-json-scenes-no-binary-bake.md),
[source-generated type registry](../../memory/decisions/0012-source-generated-type-registry.md),
[scene format 2](../../memory/decisions/0102-scene-format-2.md).

## Key types

| Type | File | Notes |
|---|---|---|
| `[Export]`, `[ExportGroup]`, `[Signal]`, `[SignalHandler]`, `[Tool]`, `[TypeName]`, `[SerializedVersion]`, `[SerializedMigration]` | [Serialization/Attributes.cs](../../MainframeEngine/Src/Serialization/Attributes.cs) | namespace `MainframeEngine` |
| `TypeRegistry`, `NodeTypeInfo`, `ExportPropertyInfo<TOwner,TValue>`, `SignalInfo`, `MigrationInfo`, `ExportHints` | [Serialization/](../../MainframeEngine/Src/Serialization/) | namespace `MainframeEngine.Serialization` |
| `ValueCodec<T>`, `Codecs`, `PropertyBag` | [Serialization/Codecs.cs](../../MainframeEngine/Src/Serialization/Codecs.cs), [PropertyBag.cs](../../MainframeEngine/Src/Serialization/PropertyBag.cs) | JSON value encodings; migration input |
| `SceneWriter`, `SceneDocument`, `ResourceTable`, `PropertyApplier` | [Serialization/](../../MainframeEngine/Src/Serialization/) | internal reader/writer |
| `Resource`, `PackedScene`, `ResourceLoader`, `SceneSaver`, `ResourceSaver` | [Resources/](../../MainframeEngine/Src/Resources/) | |
| `JsonMigration`, `JsonMigrations`, `DurableFile` | [Serialization/JsonMigration.cs](../../MainframeEngine/Src/Serialization/JsonMigration.cs), [DurableFile.cs](../../MainframeEngine/Src/Serialization/DurableFile.cs) | the version upgrade loop of JSON documents (`project.mfproj`, save games, settings); crash-safe file replacement |
| `AssetDatabase`, `AssetMeta`, `AssetIndex`, `AssetUid` | [Resources/](../../MainframeEngine/Src/Resources/) | UIDs ↔ paths |
| `NodeRegistrationGenerator` | [MainframeEngine.Generators/](../../MainframeEngine.Generators/) | Roslyn incremental generator (netstandard2.0) |
| `ConfigFile` | [Serialization/ConfigFile.cs](../../MainframeEngine/Src/Serialization/ConfigFile.cs) | Godot's `ConfigFile` over JSON: player settings and other key/value files ([below](#config-files-configfile)) |

## Property model

```csharp
public partial class DirectionalLight3D : Light3D   // `partial` is not required
{
    [Export] public Vector3 Color { get; set; } = Vector3.One;
    [Export(Range = "0,16,0.01")] public float Energy { get; set; } = 1f;
    [ExportGroup("Shadow")] [Export] public bool CastsShadows { get; set; } = true;
    [Signal] public event Action<Node3D>? BodyEntered;
}
```

- `[Export]` marks a property or field as serialized and inspector-visible. It must be readable and
  writable from the declaring assembly (public or internal; no init-only setters).
- Hints: `Range = "min,max[,step]"`, `File = "*.png,*.jpg"`, `Directory`, `Multiline`, `Flags`,
  `NodeType` (for `NodePath`), `Translatable` (player-facing text on `string`/`string[]`/`List<string>`: extracted by
  `mf-l10n`, shown with `Node.Atr`, stored as source text; see [Localization](../localization/localization.md#scene-strings)).
  `Storage` saves a member without an inspector row (Godot's `PROPERTY_USAGE_STORAGE`: `TileMapLayer.TileMapData`).
  `Handle = HandleHint.Radius|Length` on a `float` gives game nodes a stock viewport handle in the editor (a radius around
  the origin or a length along the forward axis, clamped to `Range`; [Editor](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/editor.md#range-handles-and-the-handle-api)).
  `[ExportGroup("Name")]` starts an inspector group for this and the following members (empty name ends it).
- Supported types: `bool`, integer and floating-point primitives, `string`, enums, `Vector2/3/4`,
  `Quaternion`, `System.Drawing.Color`, `Transform3D`, `Transform2D`, `NodePath`, `Resource` subclasses
  (inline or external), and arrays / `List<T>` of these. Anything else is a compile error (MFG002).
- `[TypeName("...")]` overrides the scene type name (default: the class name; names must be unique across
  loaded assemblies). `[Tool]` marks nodes that process in the editor.
- `[EditorIcon("tabler-name", Family = EditorIconFamily.Space3D)]` on a type gives it an editor icon and colour
  family (types without one inherit their nearest base type's; `""` keeps the icon and sets only the family);
  `[Export(Icon = "…")]` or `[EditorIcon("…")]` on a member sets its inspector icon. The XML doc `<summary>` of
  types and exported members becomes the editor's Add Node description and inspector tooltip. See
  [Editor: icons](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/editor.md#icons).

### Source generator

`MainframeEngine.Generators` runs on every project that references it as an analyzer (the engine, the
unit tests, every game such as the Demo):

```xml
<ProjectReference Include="..\MainframeEngine.Generators\MainframeEngine.Generators.csproj"
                  OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
```

For each class deriving from `Node` or `Resource` (generic and file-local types are skipped) it emits, in
one `TypeRegistration_<Assembly>` class, a `[ModuleInitializer]` that calls `TypeRegistry.Register` with:

- the type name, CLR type and base type, and a factory `static () => new T()` (none for abstract types or
  types without an accessible parameterless constructor);
- an `ExportPropertyInfo<TOwner, TValue>` per member: `static o => o.Member` / `static (o, v) => o.Member = v`
  and a codec chosen at compile time (`Codecs.Get<float>()`, `Codecs.EnumOf<T>()`, `Codecs.ResourceOf<T>()`,
  `Codecs.ListOf(...)`, `Codecs.ArrayOf(...)`), hints and group;
- a `SignalInfo` per `[Signal]` event: delegate type, parameter types, typed add/remove accessors and a
  forwarder factory for deferred/one-shot connections;
- `MigrationInfo`s, the serialized version and traits (node/resource/tool/abstract);
- editor metadata: the type's `[EditorIcon]` name and family (`NodeTypeInfo.Icon`/`IconFamily`, declared only — the
  editor resolves inheritance) and its doc summary (`Description`); per member `ExportHints.Icon`,
  `ExportHints.Description` and `ExportHints.Handle`. Summaries are read from the `///` trivia (no documentation file needed), stripped to
  plain text (`<see cref>` → the name, tags dropped, at most 600 characters); `<inheritdoc/>` gives none.

The pipeline is incremental: per-type models are value-equatable records, so edits that do not change a
type's shape do not regenerate. Diagnostics (all errors): MFG001 inaccessible/unwritable export, MFG002
unsupported type, MFG003 bad signal event, MFG004 duplicate type name, MFG005 invalid migration method,
MFG006 a type with exports/signals that cannot be registered (e.g. nested in a private type), MFG010
`Translatable` on a member that is not text, MFG011 an `[AnimationMethod]` that is static, generic, has `ref`/`out`
parameters or a parameter type `[Export]` cannot serialize, MFG012 a `MainframePackKey` build property that is not 32
bytes in base64 (the generator also emits the export's pack-key module initializer, [Game export → Packed
content](../export/game-export.md#packed-content)).

**Animation methods** (G1a): `[AnimationMethod]` methods get a typed invoker and a codec per parameter in the type's
registration (`NodeTypeInfo.AnimationMethods`, `FindAnimationMethod`), which `MethodTrack` keys call with arguments
parsed once from JSON ([Animation and skinning](../animation/animation.md#animationplayer)). No reflection.

**Extension point.** Models (`TypeModel` in [Models.cs](../../MainframeEngine.Generators/Models.cs)) carry
one collection per member feature; `TypeModelBuilder` fills them and each feature has its own emitter. M5 added
`Replicated` and `Rpcs` (from the same member walk) and `ReplicationEmitter`, which writes a second file,
`MainframeEngine.Replication.g.cs`, only for assemblies with networked members, without touching registration
(diagnostics MFG007–MFG009; see [Networking: replication](../networking/networking.md#replication)).

### `TypeRegistry` and `NodeTypeInfo`

- `TypeRegistry.Get(name | Type)`, `GetNearest(Type)` (nearest registered base), `All`, `CreateNode(name)`,
  `Changed` event. A lookup miss runs the module initializers of loaded assemblies that reference the engine
  (registration happens on first access to an assembly); `EnsureRegistered(assembly)` forces it.
- `UnregisterAssembly(assembly)` before unloading a game assembly; the reloaded assembly registers again
  (a same-named type from a newer load replaces the old one). This is the editor's code-reload path.
- `NodeTypeInfo.Properties` / `Signals` include base types (base first), `FindProperty`, `FindSignal`,
  `CreateInstance()`, and `DefaultInstance` — a pristine instance (created once, never added to a tree)
  that defines "default" for saving.
- `ExportPropertyInfo` offers boxed `GetValue`/`SetValue` for tools (the inspector) and `ValueEquals`/
  `CopyValue`; serialization uses the typed path.

## File format

Format 2 ([ADR 0102](../../memory/decisions/0102-scene-format-2.md)):

```json
{
  "format": 2,
  "uid": "scn_491645bea2fa",
  "resources": {
    "Sky_5kj71": {
      "type": "Sky",
      "props": {
        "Mode": "Panoramic",
        "Panorama": "Assets/Sky/sky_10_2k.png"
      }
    },
    "StandardMaterial3D_7b21a": {
      "ref": "res_7b21aa90c1d4",
      "path": "Assets/Materials/Crate.mfres"
    }
  },
  "nodes": [
    {
      "name": "Main",
      "type": "Node3D"
    },
    {
      "name": "Environment",
      "parent": ".",
      "type": "WorldEnvironment",
      "props": {
        "Sky": { "res": "Sky_5kj71" }
      }
    },
    {
      "name": "Sun",
      "parent": ".",
      "type": "DirectionalLight3D",
      "props": {
        "RotationDegrees": [-26.56506, 0, 0],
        "Color": [1, 0.95, 0.8],
        "Energy": 0.8
      }
    },
    {
      "name": "Player",
      "parent": ".",
      "instance": "scn_a12b77d03e9f",
      "path": "Assets/Scenes/Player.mfscene",
      "props": {
        "Position": [0, 0, 2]
      },
      "overrides": {
        "Hitbox": {
          "Radius": 0.5
        }
      }
    },
    {
      "name": "Badge",
      "parent": "Player/Hitbox",
      "type": "Node3D"
    },
    {
      "name": "Hat",
      "parent": "Player",
      "type": "Node3D"
    }
  ],
  "connections": [
    {
      "from": "Player/Hitbox",
      "signal": "BodyEntered",
      "to": ".",
      "method": "OnPlayerHit",
      "flags": "Deferred"
    }
  ]
}
```

- Written with `Utf8JsonWriter` (UTF-8, non-ASCII unescaped), then laid out by `SceneJsonLayout`
  (`SceneFormat.FormatJson`): two-space indent and `\n` on every OS, one member per line, except arrays of up to 16
  scalars (vectors, colours, transforms, group names) and resource references (`{ "res": "…" }`), which stay on one
  line. An array holding a string longer than 64 characters (a `TileMapLayer`'s base64 chunk lines,
  [Tile maps](../2d/tile-maps.md#serialization-one-base64-line-per-chunk)) gets one element per line. Read with `JsonDocument` (comments and trailing commas tolerated for hand edits). The `.mfmeta` sidecars and the
  runtime index use a source-generated `JsonSerializerContext`.
- **Only non-default values are written**: a property is skipped when it equals the type's
  `DefaultInstance` (codec equality; resources by reference).
- Values: vectors, quaternions, colors (RGBA floats 0..1) and transforms (column vectors + origin) are
  arrays; enums are names (flags `"A, B"`); `NodePath` is a string; non-finite floats are strings
  (`"NaN"`, `"Infinity"`); resources are `{"res": "key"}` into the table, `null` when unset.
- **`nodes`** is a flat list in tree order (parents before children, siblings in order): the root first, then every
  node **owned** by the scene root. An entry is `name`, `parent` (path from the root, `"."` for the root's children;
  the root has none), `type`, optional `v` (type version when not 1), `props` and `groups` (persistent only; the editor's viewport lock is the
  reserved group `_editor_locked`, [Editor](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/editor.md#box-selection-and-lock)).
  Reparenting a node changes its own `parent` line (and its descendants'), not the indentation of a subtree.
- **Nested instances** store the sub-scene's UID (`instance`) with the path as a hint, the instance's
  name and parent, its root properties that differ from a pristine instance of the sub-scene (`props`), and `overrides`
  keyed by path inside the instance (nodes owned by the instance or by instances nested in it). Nodes this scene
  added inside an instance are listed like any other node, their `parent` path running through it
  (`"Player/Hitbox"`). Changing a sub-scene therefore flows into every instance that did not override the value.
  The instance's `v` and `overrideVersions` (path → version, when not 1) record the type versions the
  values were written with, so they migrate like any other entry. Inline resources are compared by value
  when diffing, so an instance never records an "override" that only differs by resource identity.
- **Resources**: inline resources (no file) are written once even when referenced many times; external ones
  (`ResourceSaver.Save`d) are `ref` (UID) + `path` (hint). An inline `PackedScene` cannot be referenced (save it
  first). Table keys are `Type_xxxxx` (five base-36 digits) and **stable**: an inline resource remembers the key it
  was loaded with (`Resource.SceneLocalId`, Godot's `resource_scene_unique_id`) and keeps it on every save, so
  adding or removing a resource never renames the others. A new resource's key is hashed (FNV-1a) from where it is
  first used (node path and property, or the referencing resource's key and property), so saving the same tree twice
  writes the same bytes; an external reference's key is hashed from its UID. Collisions within a file are re-hashed.
  The table is in discovery order.
- **Format 1** files (`"root"` with nested `"children"`, resources keyed `"1"`, `"2"`… in discovery order, children
  added inside an instance listed under it with `parent` relative to the instance) still load; their numbered keys
  are not kept, so the next save writes format 2 with fresh keys.
- **Connections**: persisted (`ConnectFlags.Persist`) connections between nodes of this scene, made in it
  (not in a sub-scene's file), with paths relative to the root; extra flags as `"flags"`.
- Unknown types load as **`MissingNode`/`MissingResource`**, keeping the type name, version and raw
  properties, and are written back unchanged (their children load normally). Resources their raw properties
  reference (`{"res": key}`) are resolved and re-keyed into the new file's table, so they survive a re-save (M3).
- **Removed engine types** (`RemovedNodeTypes`, M3) load as their replacement instead: `Box3d`/`Quad` become
  `MeshInstance3D`s with a primitive mesh and a material carrying their colour; saving writes the new type. Games
  can register upgrades for their own retired types (a type-level counterpart of `[SerializedMigration]`).
- Files other than `.mfscene`/`.mfres` (images, models) are **imported** — see [Asset pipeline](asset-pipeline.md);
  a scene instancing a model stores its UID + path like any nested scene. Unknown properties are
  ignored with a warning; a bad value throws `InvalidDataException` naming the file, node and property.

## Loading and instancing

```mermaid
flowchart LR
    F["*.mfscene"] -->|"ResourceLoader.Load (cached by UID)"| PS["PackedScene (parsed document)"]
    PS -->|"Instantiate()"| T["new node tree: factories + generated setters"]
    T --> R["resources: inline (shared per PackedScene) / external (ResourceLoader)"]
    R --> N["nested instances → Instantiate recursively, apply props + overrides"]
    N --> O["owners assigned, persistent groups added"]
    O --> C["persisted connections bound (OriginScene = root)"]
    C --> A["caller: parent.AddChild(root) → EnterTree / Ready"]
```

- `PackedScene.Instantiate()` builds the tree **outside** the scene tree: no lifecycle callbacks run until
  the caller adds it. Nodes from the file get `Owner` = scene root (inner nodes of a nested instance keep
  the instance root as owner); the root's `SceneFilePath` is the scene file. Self-instancing (directly or
  through a nested scene) is rejected.
- `PackedScene.Pack(root)` (Godot's `pack`) and `PackedScene.Parse(json)` create in-memory scenes;
  `Instantiate<T>()` casts the root.
- `ResourceLoader.Load<T>(pathOrUid)` loads `.mfscene`/`.mfres` files, caches them by UID (and path) and adds
  a reference; `Resource.Release()` drops it and the last release evicts the resource (`OnUnloaded`, once,
  which also releases the external resources it loaded). Both are thread-safe: the count changes and the last
  release evicts under the cache's lock, `OnUnloaded` runs outside it. `ClearCache()` runs at engine shutdown. A
  `PackedScene` holds one reference on each external resource and sub-scene it uses — including those of
  content it had before a re-save, which live instances may still use — until it unloads.
  `SceneTree.ChangeSceneToFile` holds the scene's reference while the scene is current.
- `ResourceLoader.LoadThreaded<T>(pathOrUid)` (Godot's `load_threaded_request`) loads on the thread pool and returns a
  `ResourceLoadTask<T>`: poll `Status` (`InProgress`, `Loaded`, `Failed`), take `Result` (the reference is the caller's;
  `Dispose` releases one nobody took). The cache is thread-safe and shared with `Load`.

### Asynchronous loading (ADR 0183)

`SceneTree.ChangeSceneToFileAsync(pathOrUid, SceneLoadOptions?)` changes the scene without blocking the main loop and
returns a `SceneLoad`. Nodes are cheap and side-effect free and `Instantiate` builds outside the tree, so most of the
work runs on a worker thread:

| Stage | Thread | Work |
|---|---|---|
| `Loading` | worker | `ResourceLoader.Load<PackedScene>` (and its external resources) |
| `Instantiating` | worker | `Instantiate()`, outside the tree |
| `Preparing` | worker | each `ISceneLoadable` in the scene (depth-first): `LoadInBackground(SceneLoadProgress)` |
| `Decoding` | thread pool | `ImagePrefetch`: the images of the textures created so far, and their coverage mip chains |
| `Entering` | main | the scene replaces the current one at the start of a tick (its `OnReady` run; the tree holds the loader reference) |
| `WarmingUp` | main | `WarmUpFrames` (default 2) frames rendered behind the loading screen, until every loadable's `PollLoaded` is true |
| `Done` / `Failed` / `Canceled` | — | `Completed` is raised; `Error` holds a failure |

- **`ISceneLoadable`** (both members optional): `LoadInBackground` builds what `OnReady` would — child nodes,
  meshes, CPU data — while the node is outside the tree; never touch the tree, servers, Vulkan, RmlUi, physics or audio
  there. `PollLoaded` runs once per frame after the scene entered, for work that needs frames (GPU warm-up). The
  synchronous path never calls either, so `OnReady` must still do the work when `LoadInBackground` did not run.
  `LoadWeight` sets the node's share of the bar. Engine helpers for loadables: `Terrain3D.BuildNow()` (chunks,
  collision, water, foliage tiles) and `TreeScatter.Rebuild(progress)` (variants, impostors, batches) build before the
  node enters the tree, and their ready then skips the build.
- **Scenes of entities** ([docs](entity-scenes.md#changing-scenes)) load the same way. Reading one makes everything, so `Instantiating` and `Preparing` do not occur, and `SceneLoad.Scene` stays null.
- **Progress** (`Progress`, 0–1, never back) weights the stages: loading 6 %, instantiating 4 %, preparing 55 % (split
  by `LoadWeight`, each loadable reporting through its `SceneLoadProgress.Report(fraction, stage)`), decoding 12 %,
  entering 5 %, warming up 18 %. `StageText` is the newest label of a loadable still at work, else the stage's own.
- **`ImagePrefetch`** (internal): while a load runs, textures created on its flow (`Texture2D.FromFile`, and
  `FromPixels` with `PreserveAlphaCoverage`) queue their decode / mip chain on the thread pool; `Texture2D.DecodePixels`
  (a copy), the GPU upload and terrain layer packing (shared, read-only) find them ready. Held until the load
  completes, then dropped.
- **Cancellation**: `SceneLoad.Cancel()`, a newer `ChangeScene*`/`UnloadCurrentScene` or `Shutdown` cancel a load in
  progress; the worker stops at its next check (`SceneLoadProgress.CancellationToken`) and what it built is freed on the
  main thread. **Errors** (a missing file, a loadable that throws, an `OnReady` that throws while entering) end in
  `Failed` with the current scene untouched (or the half-entered one).
- **Instance loads** ([ADR 0238](../../memory/decisions/0238-editor-async-loading.md)):
  `SceneTree.InstantiateSceneAsync(pathOrUid, enter, options?)` runs the same stages for a scene the caller places:
  `enter(root, packed)` replaces the `Entering` stage's scene change and takes ownership of the `PackedScene`. The
  editor opens its tabs this way. These loads never cancel or get cancelled by scene changes and do not count for
  `IsLoading`; `SceneLoad.ChangesScene` tells them apart.
- **Edit mode** (ADR 0238): a load started in a `SceneTree.EditMode` tree skips the loadables whose own callbacks the
  tree would not run (`EditModeScripts` types that are not `[Tool]`) and tells the others through
  `SceneLoadProgress.EditMode`, so they build what their edit-mode ready builds.
- **Late textures and pacing** (ADR 0238; `SceneLoadOptions.PaceWarmUp`, off by default, on for the editor's tabs):
  from `WarmingUp` on, the load's `ImagePrefetch` also takes textures that
  process-wide caches created before the load (model imports, tree materials, the same scene opened again): when the
  first GPU upload of such a file texture finds no prepared pixels, `ImagePrefetch.Defer` queues its decode on the pool
  and the material keeps its fallback for those frames (terrain splat packing waits likewise). Meanwhile
  `SceneLoadPacing` caps the GPU resources the mesh renderer creates for new nodes at 100 ms per frame (the rest wait for
  later frames). The warm-up ends only when no late decode is pending and a frame created everything it met. Off, the
  warm-up keeps its frame count (games' captures and physics timelines count on it).
  `SceneLoad.StageDetail` is the stage's detail line ("112 / 274 textures", "40 objects to upload").
- `SceneTree.CurrentLoad` is the load in progress; `SceneTree.IsLoading` is true while one runs or a `LoadingScreen` is
  shown. Tests: `SceneLoadTests` (stages and monotonic progress, a worker-built loadable, the loop ticking while a
  loadable blocks, sync/async equivalence of the saved and live trees, failures, cancellation, replacement, hold,
  `LoadThreaded`; instance loads, edit-mode loadables, pacing), `ImagePrefetchTests` (late textures), `LoadingScreenTests`; the Forest's `ValleyTests` compare its valley built both
  ways node for node.
- References from files resolve by UID first; the path is only a hint, so a moved file still loads (with a
  warning when the UID is unknown but the hint exists).

## Saving

- `SceneSaver.Save(root, path)` writes the nodes owned by `root` (runtime-spawned children are skipped),
  nested instances as references + overrides (diffed against a freshly instantiated pristine copy), the
  resources they use and the persisted connections. The file's UID is kept across saves (read from the
  existing file or the asset database; a new `scn_` UID otherwise), the database is updated and a cached
  copy of the scene picks up the new content. Writes go through `DurableFile` (below).
  `SceneSaver.ToJson(root, uid)` serializes without touching disk.
- Before writing, `SceneSaver.Save` calls the internal `ISceneSaveHook.OnSceneSaving(scenePath)` on every node under
  the root that the scene or one of its instances owns (runtime children without an owner, such as a `[Tool]` node's
  generated terrain, are skipped with their subtrees: they are not saved, ADR 0169). Nodes with data of their own write it there: a [`Terrain3D`](../worlds/terrain.md) saves
  its layer images and `terrain.mfres` into `<scene>_terrain/`. A throwing hook fails the save before the scene file is
  written. `ToJson` runs no hook.
- `ResourceSaver.Save(resource, path)` writes a `.mfres` (`format`, `uid`, `type`, `v`, `resources`,
  `props`) and makes the resource external (`ResourcePath`, `Uid`), so scenes reference it from then on.

### Durable writes (`DurableFile`)

`DurableFile.Write(path, bytes, backups)` replaces a file so that a crash or power loss at any point leaves a complete
copy. `ResourceSaver.WriteAtomically` uses it with no backups for `.mfscene`, `.mfres` and `project.mfproj`; save games
use it with rolling backups ([Project and GameHost → Save games](../engine/project-and-gamehost.md#save-games)).

1. Write `path.tmp` with a `FileStream` and `Flush(flushToDisk: true)` (`fsync` / `FlushFileBuffers`).
2. First write (no target yet), or no backups: move the temp file over the target.
3. Otherwise rotate `.bak{N-1}` → `.bak{N}` … (the oldest falls off), then `File.Replace(tmp, path, path.bak1)`.

On Windows the replace is `ReplaceFileW` (atomic); on Unix it is a hard link plus a rename. At every moment the target,
`.bak1` or a fully flushed `.tmp` is complete, so a reader that validates its data tries `RecoveryCandidates(path,
backups)` in that order (target, `.tmp`, `.bak1` … `.bakN`), puts the first good one back with `Restore`, and moves a
damaged target aside with `QuarantineCorrupt` (`path.corrupt-{utc}`, never deleted). .NET cannot `fsync` a directory,
so a rename can still be lost on power failure on some file systems; the same recovery order covers it. The steps run
through an internal `IDurableFileOps` shim, which the tests use to simulate a crash between any two of them.

## UIDs and the asset database

- UIDs are a kind prefix and 12 lowercase hex digits (`scn_`, `res_`, `tex_`, `aud_`, `mdl_`, `ast_`); 8–16
  digits are accepted. 48 bits keeps accidental collisions across branches negligible (the original sketch
  used 32).
- Scene and resource files carry their own `uid`. Other assets get a **`<file>.mfmeta`** sidecar
  (`AssetMeta`: `uid`, `importer`, `settings`), written only when something needs one: import settings, a tool or a bake (`WriteMeta`, `ReadOrCreateMeta`,
  `Scan(createMissingMeta: true)`). The editor never writes one just because it opened a project or saw a new file
  (#222): an asset without one has no UID, and scenes refer to it by `path` alone. Files being
  written (`*.tmp`: saves, bake stages; anything inside a `*.partial/` folder: a recording's streams while it records
  into `Assets/Video/Recordings`) are never assets and get none; that scan also deletes a `*.tmp.mfmeta` whose temporary
  file is gone.
- `AssetDatabase` maps UID ↔ project-relative path (`/` separators). `Refresh()` reads
  `Assets/assets.index.json` when present (shipped builds; `WriteIndex()` produces it) and scans `Assets/`
  otherwise; `AssetDatabase.Current` (rooted at `ContentPaths.BaseDirectory` — the app folder, never the working
  directory, since M3) fills itself lazily on the first UID lookup. `Move(from, to)` moves a file and its meta and updates the map.

## Versioning

- **File format**: `format` (currently 2). Newer formats are rejected; older ones load (format 1 differs in layout
  only: `SceneDocument.Parse` reads both).
- **Other JSON documents** (`project.mfproj`, save games, settings) share one upgrade loop: `JsonMigrations.ReadVersion`
  reads the version key (missing means 1; newer than the build or below 1 throws `InvalidDataException`), then
  `JsonMigrations.Upgrade(root, version, current, migrations, source, what)` runs `JsonMigration(From, Action<JsonObject>)`
  steps one at a time on the JSON tree, and only then is the tree read into the typed object; a missing step throws
  naming the file and `what` ("save version"). Saving always writes the current version. Steps are static lambdas over
  `JsonObject`: no reflection, trim- and AOT-safe. `ProjectSettingsFormat.Upgrade` and its `ProjectMigration` are a thin
  wrapper over it. Save games carry two numbers: `format` (the engine's container, engine migrations) and `version` (the
  game's payload, the game's `SaveSchema` migrations).
- **Types**: `[SerializedVersion(n)]` sets a type's layout version (default 1); entries store `v` when it is
  not 1. On load, `[SerializedMigration(from)]` methods (`static void M(PropertyBag)`) upgrade older data
  step by step (rename, convert or drop properties) before it is applied; saving writes the current
  version. Example: `MigratedNode` in the unit tests renames `Velocity` → `Speed` (v1→v2) and widens a
  scalar `Size` to a vector (v2→v3).
- **Moving properties into a new sub-resource.** `PropertyBag.SetInlineResource(name, typeName, bag)` stores
  `{"type": …, "props": {…}}` as a value; the resource codec reads that shape as a new inline resource of the file
  (`DeserializationContext.CreateInlineResource`, whose `{"res": …}` references resolve against the file's table). Only
  migrations produce it: the next save writes an ordinary sub-resource. `WorldEnvironment` v1 → v2 (ADR 0169) moves its
  tonemap, auto exposure, glow, light shafts, SSAO and adjustment keys (`PostProcessProfile.MovedPropertyNames`) into an
  inline `PostProcessProfile` on `PostProcess`; an entry without them gets none. Instance overrides migrate the same way
  (a v1 override of a post key replaces the instance's profile with an inline one).
- **A changed default.** Files omit default values, so changing one changes what old files mean. Bump the version and
  write the old default back when the property is absent: `StandardMaterial3D` v1 → v2 (ADR 0255) adds
  `ShadingMode: BlinnPhong` to materials that had none, now that `Pbr` is the default; `OmniLight3D`/`SpotLight3D`
  v1 → v2 (#304) add `CastsShadows: true` to lights that had none, now that they default to no shadow. Migrations also run for entries
  with no `props` at all (every property at its default), and what they add is applied.

## Config files (`ConfigFile`)

`ConfigFile` is Godot's `ConfigFile` (sections holding keys) for options and other small key/value data; the player's
`settings.json` ([`UserSettings`](../engine/project-and-gamehost.md#user-settings)) is one. Two deviations from Godot: the file is
JSON (one parser, the same `JsonMigrations`, readable by every tool) and values are typed through overloads
(`GetBool`/`GetInt`/`GetDouble`/`GetString`/`GetStrings`, `SetValue(…)`) instead of a Variant, so reading a number
never boxes. Structured values go through the game's source-generated `JsonTypeInfo<T>` (`Get<T>`/`Set<T>`): no
reflection, trim- and AOT-safe.

```json
{
  "format": 1,
  "version": 1,
  "game": { "subtitles": true, "fov": 80 }
}
```

- Each section is a top-level object; `format` (the engine's container layout, `ConfigFile.CurrentFormat`) and
  `version` (the game's own, `ConfigFile.Version`; 0 = not versioned, not written) are reserved. Comments and trailing
  commas are tolerated (`SceneFormat.ReadOptions`); a top-level value that is not an object is dropped with a warning.
  Writing is UTF-8, LF, indented.
- **Never crashes on player edits.** A value of the wrong type returns the caller's default and logs one warning per
  key (writing the key forgets it). Erasing a section's last key erases the section, as in Godot; a null string or
  structured value erases the key.
- **Load** (`ConfigFile.Load(path, currentVersion, migrations)`): a missing file is an empty config. An unparseable
  file is moved aside as `path.corrupt-{utc}` (`DurableFile.QuarantineCorrupt`), then `DurableFile.RecoveryCandidates`
  (a flushed `.tmp`, then `.bak1`) are tried and the first valid one is restored as the file; failing that the config
  starts empty. A newer `format` or game `version` is never moved or rewritten: the config starts empty with an error
  logged, and the newer content survives as the backup of the next save. `ConfigFile.Parse` is the strict variant and
  throws `InvalidDataException`.
- **Versions.** With `currentVersion` > 0, an older `version` (missing = 1) runs through the game's `JsonMigration`
  steps (`JsonMigrations.Upgrade`) before any value is read, and `Version` becomes `currentVersion`; with 0 the file's
  own `version` is kept as is. Engine `format` steps work the same way (none yet).
- **Save** writes through `DurableFile.Write` with one backup (`.bak1`): temp file, flush to disk, replace.
- The values live in a `JsonObject` tree: meant for options, not per-frame reads (callers cache values).

## Performance

Saving and loading run at load time and may allocate. Measured with BenchmarkDotNet
([baseline.json](../../Tests/MainframeEngine.Benchmarks/baseline.json)): `SceneSaveLoadRoundTrip1k`
(serialize, parse and instantiate a 1 000-node scene).

## Game value types

A game struct marked `[SerializableValue]` may be an `[Export]` type (or an array/list element) once its codec is
registered (`Codecs.Register(Codecs.FloatArray<T>(...))`, before anything loads). Generated registration uses
`Codecs.Deferred<T>()`, which looks the codec up when a value is read or written, so a module initializer of the game can
register it in any order. Crash Site Defense uses this for its copies of Godot's math structs (`Godot.Vector2`, `Color`, …).
The engine's own value types register built-in codecs in `Codecs`: `ShaderParameter` (ADR 0205) and `SpriteFrame`
(ADR 0223: six numbers `[texture, x, y, w, h, duration]`, so a `SpriteFrame[]` writes one frame per line).

## Known issues

- Renaming a node inside a sub-scene breaks overrides that target it by path.
- Generator models keep source spans (for diagnostics), so an edit above a node type in its file regenerates
  the registration file (still correct; only the incremental cache is missed).
- Saving a node instantiated from an in-memory `PackedScene` (no file) as part of another scene writes only
  the instance root: its inner nodes are owned by the instance, not the saved scene.
- Connection binding uses reflection (`Delegate.CreateDelegate`, `MethodInfo.Invoke` for deferred/one-shot
  forwarders); fine for load time, not trimming-safe yet.
- Resource reference counting covers loader references only; nodes do not add or release references when
  a resource property changes.

## Related docs

[Scene graph & nodes](../engine/scene-graph-and-nodes.md) · [Demo](../tools/demo.md) · [Testing](../tools/testing.md) ·
[Editor](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/editor.md) · [Networking: replication](../networking/networking.md#replication) ·
[Shaders](../shaders/shaders.md)

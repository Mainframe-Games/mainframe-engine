# Animation and skinning

## Purpose

Keyframe animation of any node property and skeletal animation of 3D characters (G1a, G1b; ADRs 0207, 0208, 0244):
`Animation`s with transform, value, bezier, method, audio and event tracks, played by an `AnimationPlayer` with
crossfades, queues, signals and root motion (ADR 0210) that a `CharacterBody3D` applies; `Skeleton3D` bones, skinned
`MeshInstance3D`s drawn through a compute pre-skinning pass and `BoneAttachment3D`; skinned glTF/FBX characters import
with their clips; and the editor's **Animation panel**, a timeline that keys, previews and edits animations. Names
follow Godot 4. The authoring tools for Claude-made clips are [Animation authoring](../proposals/animation-authoring.md)
(G1e shipped: root motion).

```mermaid
flowchart LR
    I["ModelImporter (Assimp)<br/>bones · skins · clips · .mfmeta / glTF extras"] --> S[Skeleton3D]
    I --> M["MeshInstance3D + Skin<br/>(Joints/Weights)"]
    I --> P["AnimationPlayer<br/>AnimationLibrary → Animation"]
    P -->|"bone poses (typed calls)"| S
    P -->|"values: PropertyBinding (typed, no boxing)"| V[Node properties]
    P -->|"method keys: generated invokers"| V
    P -->|"AnimationEvent / Finished / Changed"| G[Game code, also headless]
    P -->|"root motion per update"| B["CharacterBody3D.ApplyRootMotion → MoveAndSlide"]
    S --> A[BoneAttachment3D children]
    S --> K["SkinState: palette + posed bounds"]
    M --> K
    K --> C["RenderServer.SkinMeshes<br/>Skin.vk.comp per instance"]
    C --> D["Every mesh pipeline draws the skinned buffer<br/>(lit, shadows, outline, ids, prepass)"]
```

Code: [`Src/Animation/`](../../MainframeEngine/Src/Animation/) (`Animation`, tracks, `AnimationLibrary`,
`AnimationPlayer`, `AnimationValueOps`/`PropertyBinding`, `AnimationMethodAttribute`), [`Scene/Nodes3D/Skeleton3D.cs`](../../MainframeEngine/Src/Scene/Nodes3D/Skeleton3D.cs),
[`Skin.cs`](../../MainframeEngine/Src/Scene/Nodes3D/Skin.cs) (`Skin`, `SkinState`),
[`BoneAttachment3D.cs`](../../MainframeEngine/Src/Scene/Nodes3D/BoneAttachment3D.cs),
[`Rendering/Meshes/MeshSkinning.cs`](../../MainframeEngine/Src/Rendering/Meshes/MeshSkinning.cs) (`MeshSkinner`,
`SkinnedMeshGpu`), [`Assets/Shaders/Skinning/Skin.vk.comp.slang`](../../MainframeEngine/Assets/Shaders/Skinning/Skin.vk.comp.slang),
[`Resources/Import/ModelAnimationImport.cs`](../../MainframeEngine/Src/Resources/Import/ModelAnimationImport.cs).

## Skeletons, skins and attachments

- **`Skeleton3D`** (a `Node3D`): `BoneNames`, `BoneParents` (−1 for roots, parents before children) and `BoneRests`
  (relative to the parent) are what a scene saves. Poses (`SetBonePosePosition/Rotation/Scale`, `SetBonePose`,
  `ResetBonePoses`) start at the rests and are not saved. `GetBoneGlobalPose` (skeleton space) recomputes the global
  poses once after a change, parents first. `FindBone` takes a span (no allocation); `AddBone` builds skeletons in code.
  A pose change inside a tree queues one deferred update per frame (a static callback, no allocation), which moves the
  attachments and raises `SkeletonUpdated`; `ForceUpdatePose` does it now.
- **`Skin`** (resource): `BindNames` (the bone of each joint, matched by name; re-matched when the bones change) and
  `BindPoses` (inverse bind matrices, mesh space → bone space). Without a skin, joint `i` is bone `i` bound at its rest.
  At most `Skin.MaxJoints` (256) joints.
- **Skinned surfaces:** `MeshSurface.Joints` (four per vertex) and `Weights` (one `Vector4` per vertex, summing to 1;
  all-zero weights leave a vertex unskinned, so a mesh can mix skinned and static surfaces). `Mesh.IsSkinned`.
- **`MeshInstance3D.Skeleton`** (default `..`, Godot's) and **`Skin`**. `GetSkeleton()` returns the skeleton a skinned
  mesh follows; without one it draws its bind pose (the editor warns).
- **`BoneAttachment3D`**, a child of the skeleton, sets its transform to `BoneName`'s skeleton-space pose whenever the
  pose changes: put a tool, a hat or a light under it. Its own transform is overwritten.
- **Ragdolls:** a `PhysicalBoneSimulator3D` child with `PhysicalBone3D` bodies follows the animation and, once
  simulated, writes the bones' poses after the `AnimationPlayer` (ADR 0212,
  [Physics joints → Ragdolls](../physics/physics-joints.md#ragdolls)); the editor's Skeleton3D inspector creates one. Active
  ragdolls (G9.10c, ADR 0235) pull the simulated bodies towards the animated pose with drives and holds, so the
  character keeps its pose under physics ([Active ragdolls](../physics/physics-joints.md#active-ragdolls)).

## Runtime IK: `TwoBoneIk3D`

Issue #313 ([ADR 0311](../../memory/decisions/0311-ragdoll-drives-from-node-writes.md)), Godot's `TwoBoneIK3D`: a node
that, every frame after the animation, turns a chain's root and middle joint so its end reaches a target, the middle
joint bending towards a pole. It plants a foot while kneeling or on stairs, or reaches a hand for a rail.

| Member | Notes |
|---|---|
| `Target` | The node the end reaches for (its global position) |
| `Pole` | The node the middle joint bends towards; empty keeps the bend of the animated pose |
| `Influence` | 0–1: the animated pose (0) to the solved one (1) |
| `UseTargetRotation` | The end also takes the target's rotation (a planted foot staying flat) |
| `Root`, `Middle`, `End` ("Nodes") | A chain of `Node3D`s, each below the one before (other nodes may sit between): box-limbed characters without a skeleton |
| `RootBone`, `MiddleBone`, `EndBone` ("Skeleton") | Bones, when the node is a child of a `Skeleton3D` (used instead of the nodes) |
| `DistanceToTarget`, `Solve()` | How far the end was left from the target (out of reach); `Solve` runs it now |

- **Math:** `TwoBoneIk.SolveMid` (G1c's pose baker's), then each joint turns by the shortest arc (its own twist is kept),
  the middle joint after the root has moved; `Influence` takes that fraction of each turn. A target out of reach
  straightens the chain towards it.
- **No feedback:** a joint whose rotation still equals what the last solve wrote was not re-posed by the animation (no
  track, a paused player), so it is solved from its stored animated rotation, as `PhysicalBoneSimulator3D` keeps its
  animated poses. A partial influence is then stable frame after frame.
- **Order:** `ProcessPriority` 900, after the `AnimationPlayer` and before a `PhysicalBoneSimulator3D` (1000); in the
  editor only inside a running Simulate. 0 B per frame.
- **On all cores** (#368, [ADR 0334](../../memory/decisions/0334-ik-with-the-poses-ragdoll-drives-with-jolt.md)): on a skeleton the node only notes the target, the pole and the weight in its update. The chain
  is solved with the poses that wait (below), after the clip's pose and before the matrices. `AnimationBenchmarks.LegIk1k`, 500
  characters with both feet on targets: 0.55 ms on a 4-core cloud machine, 1.85 ms before.

## AnimationPlayer

`Animation` (resource; name = `ResourceName`): `Length`, `LoopMode` (`None`, `Linear`, `PingPong`), `Step` (the
editor's snap, 1/30 s) and `Tracks`. Every track has `Path` (from the player's `RootNode`), `Enabled` and ascending
`Times` in seconds; values are parallel arrays:

| Track | Target | Values |
|---|---|---|
| `Position3DTrack`, `Rotation3DTrack`, `Scale3DTrack` | a `Node3D`, or a `Skeleton3D` bone with `Bone` | `Vector3[]`/`Quaternion[]` |
| `ValueTrack` | any animatable `[Export]` property: `Property` = `"Energy"`, `"Position"`, `"Position:y"`, `"Modulate:a"` | `Components` floats per key; `Update` `Continuous` or `Discrete` (only the key's value, as the playhead reaches it) |
| `BezierTrack` | one float property (or component) | `Values` + per-key `InHandles`/`OutHandles` (time, value offsets): the cubic Bézier through the keys, solved for time |
| `MethodTrack` | a node's `[AnimationMethod]` methods | `Methods` (a name per key) + `Arguments` (a JSON array per key, `[]`, `[2, "open"]`) |
| `AudioTrack` | an entity with an `AudioEmitter`, `AudioEmitter2D` or `AudioEmitter3D`: only an [`Animator`](entities.md) plays it | `Streams` + `StartOffsets` (seconds into the stream) |
| `EventTrack` | — | `Names`: raised as `AnimationEvent(animation, name)` |

The transform and value tracks are `InterpolatedTrack`s: `Interpolation` `Nearest`, `Linear` (rotations slerp, shortest
arc) or `Cubic` (Godot's cubic in time through the neighbouring keys, spherical for rotations; a missing neighbour is
mirrored, so the ends do not overshoot), per-key `Transitions` (Godot's easing exponent, `Mathf.Ease`: 1 linear, above 1
ease in, below 1 ease out, negative in-out) and `LoopWrap` (on a looping animation the last key blends into the first;
off, the value holds). Bools, integers and enums are always discrete.

**Bindings.** A value track binds once per animation through the property's generated registration:
`PropertyBinding.Create(node, "Position:y")` returns a typed `PropertyBinding<TOwner, TValue>` over the setter, and
`AnimationValueOps.Get<T>()` packs and unpacks the value as floats (floats, doubles, integers, bools and enums directly;
vectors, quaternions, both colour types, `Vector2I`, rects and any game `[SerializableValue]` struct with a float-array
codec through `IFloatVectorCodec<T>`). A `:x`/`:y`/`:z`/`:w` (or `:r`/`:g`/`:b`/`:a`) suffix animates one component and
leaves the rest. No reflection and no boxing: writes allocate nothing. An unknown property or type is logged once at bind
time and the track skipped.

**Method tracks.** `[AnimationMethod]` on an instance method (public or internal, non-generic, by-value parameters of
types `[Export]` supports, resources excepted) makes the source generator emit a typed invoker and a codec per parameter
(`NodeTypeInfo.AnimationMethods`, `FindAnimationMethod`); anything else is error MFG011. The key's JSON arguments are
parsed once at bind time (missing trailing arguments take their defaults), so calls allocate nothing. The engine marks
`Play`/`Stop` on the audio players and `Restart` on the particle nodes. `CallbackModeMethod` is `Deferred` (after the
update's values are applied, in key order; default) or `Immediate` (as the playhead passes the key).

**Audio tracks** start the key's stream on the target player at the key's offset (a key crossed late starts that far
in) and stop it when the animation stops.

`AnimationLibrary` is a list of animations; its `ResourceName` prefixes them (`""` the default library,
`"moves/roll"`). `AnimationPlayer` (Godot's API):

- `Play(name = "", customBlend = -1, customSpeed = 1, fromEnd = false)`, `PlayBackwards`, `Pause`, `Stop(keepState)`,
  `Seek(seconds, update)`, `Queue`/`ClearQueue`, `Advance(delta)`; `Autoplay`, `SpeedScale`, `PlaybackDefaultBlendTime`,
  `RootNode` (default `..`), `Active`, `CallbackModeProcess` (`Idle`: `OnProcess`; `Physics`: the fixed step; `Manual`:
  only `Advance`).
- `CurrentAnimation` (`""` when not playing), `AssignedAnimation`, `CurrentAnimationPosition`, `CurrentAnimationLength`,
  `IsPlaying()`, `IsBlending`, `GetPlayingSpeed()`. Fit a clip to a gameplay duration with
  `Play(name, customSpeed: (float)(length / seconds))` or `SpeedScale`.
- Playing the animation that is playing (or paused) continues it; a finished one restarts.
- `BlendTimes`: `AnimationBlendTime` entries (`From`, `To`, `Seconds`) override the default crossfade per pair (Godot's
  blend times).
- `GetSyncState()`/`ApplySyncState(state)`: the current animation, position and playing flag for a late-joining peer.
- **Signals:** `AnimationStarted(name)`, `AnimationFinished(name)` (non-looping only), `AnimationChanged(old, new)` (a
  queued animation took over), `AnimationEvent(animation, event)`.
- **Events, method and audio keys** fire when the playhead passes their key, in play direction, across loop wraps (once per ping-pong pass);
  the first frame of a play includes keys at the start; `Seek` raises none. Events are collected while the pose is
  evaluated and raised after it is applied, so handlers can call `Play`.
- **Crossfade:** `Play` with a blend (custom, else `PlaybackDefaultBlendTime`) keeps the old animation advancing and mixes
  per channel (transforms and values; discrete values switch at half the blend): both → lerp/slerp by the blend weight; only the new one → its value; only the old one → toward the bone's
  rest (a node: its value when the blend started). A `Play` during a blend starts a new one from the pose as it is at that
  moment (captured, held still).
- **Binding** happens once per animation (first play, or after its `Version` changed): paths and bone names resolve to
  slots shared by every animation of the player. Each frame finds the key from a per-track cursor, interpolates and
  calls the typed setter. Steady playback, crossfades, events, value tracks and method keys allocate nothing
(`AnimationHeadlessTests`, `ValueTrackTests`' 1 000-node gate; `AnimationBenchmarks`).
- **Poses on all cores** (#366, ADR 0332). An update moves the playhead, collects events and root motion and writes nodes and
  values at once. For a skeleton it only notes which clips are at which time (`SkeletonPoser.Request`). The first read or write of any
  bone then works out every waiting pose of the tree as one job (`SkeletonPoseQueue`), skeleton-space matrices included; the end of the
  frame's process does it at the latest. Nobody can see an old pose, so nothing changes for game code. To get all cores, let the players
  update first and read bones after them (`SkeletonUpdated`, a later node), not one player and its bones after the other.
- **Physics bodies:** animate an `AnimatableBody3D`/`2D` with `CallbackModeProcess = Physics`; its motion becomes a
  velocity for the step and characters standing on it ride along ([Paths → Moving platforms](../navigation/paths.md#moving-platforms-g135)). The editor
  warns about a `StaticBody3D` moved by a track (it teleports) and a body animated outside the physics callback.
- **Determinism and servers:** the pose and the events depend only on (clip, time), so peers that start clips from
  replicated state agree; nothing needs a renderer, so animations and events run under `HeadlessHost` too.

## Root motion

Clips that travel (a walk covering ground, a leap, a turn) move a character body instead of sliding away from it
(ADR 0210, Godot's `root_motion_track`):

- **`AnimationPlayer.RootMotionTrack`** (a `NodePath` to the `Skeleton3D`, relative to `RootNode`; empty: off),
  **`RootMotionBone`** (empty: the skeleton's first root bone) and **`RootMotionVertical`** (default false). A rig with a
  bone above the hips (Unreal's `root`) uses that bone; one whose hips are the top bone (Mixamo, Blender rigs) uses the
  hips. The bone's pose is read relative to its parent.
- **Taken out of the pose:** the bone's horizontal position and its yaw (the twist about its parent's +Y), relative to
  its rest; vertical position too with `RootMotionVertical`. Everything else stays: the hips keep their rest position
  horizontally and their rest facing, while a crouch or a jump's arc still moves them up and down.
- **Reported per update:** `GetRootMotionPosition()` (skeleton space, in the facing the character had at the start of
  the update) and `GetRootMotionRotation()` (a turn about the skeleton's +Y). Each update replaces them (zero when
  nothing played), so read them once per update. A body that moves by the position and then turns by the rotation
  retraces the clip's path.
- **Loops, direction, crossfades:** the update is split into stretches of clip time without a wrap (the same stretches
  that raise events), each adding `value(to) − value(from)`; a loop wrap therefore adds the clip's whole displacement
  (a stretch over the whole clip adds its whole turn, the sum of its key-to-key turns, so a clip turning 360° loops
  right), and backwards or ping-pong play subtracts. Crossfades lerp the two clips' motion by the blend weight; a clip
  without root tracks contributes none. `Play`, `Seek` and clip switches never jump: nothing depends on the previous
  update's sample. Turns per update must stay under half a circle.
- **`CharacterBody3D.ApplyRootMotion(player)`** turns the motion into world space with the skeleton's global basis (its
  scale included), sets `Velocity` so the next `MoveAndSlide` covers it in one step (only the horizontal part without
  `RootMotionVertical`, so the game's gravity still applies) and turns the body by the yaw now:

```csharp
public sealed class Walker : CharacterBody3D
{
    private AnimationPlayer? _player; // CallbackModeProcess = Physics, RootMotionTrack = "Armature", RootMotionBone = "Hips"

    protected override void OnReady() => _player = GetNode<AnimationPlayer>("Model/AnimationPlayer");

    protected override void OnPhysicsProcess(float delta)
    {
        if (_player is not null)
            ApplyRootMotion(_player);
        Velocity -= UpDirection * (9.81f * delta);
        MoveAndSlide();
    }
}
```

- The player should run in the `Physics` callback mode, one motion per physics step (the editor warns otherwise). A body
  that processes before its player (its parent) moves by the previous step's motion: one step late, nothing lost.
- Steady root motion with crossfades and `MoveAndSlide` allocates nothing; the motion depends only on clip time and the
  fixed step, so it is deterministic and runs under `HeadlessHost`.

## GPU skinning: compute pre-skinning

```mermaid
sequenceDiagram
    participant RS as RenderServer
    participant MR as MeshRenderer
    participant SK as MeshSkinner
    participant G as GPU
    RS->>MR: PrepareFrame: Prepare(view) per view
    MR->>MR: skinned node: PrepareSkin (palette + posed bounds, once per frame), per-instance MeshGpu view, queue
    RS->>RS: BeginFrame
    RS->>SK: SkinMeshes → Dispatch(cb)
    SK->>G: barrier (vertex input → compute), palettes into the slot's ring, Skin.vk.comp per instance
    SK->>G: barrier (compute write → vertex attribute read)
    RS->>G: shadows, offscreen views and picking, prepass, scene pass: the skinned buffers as plain vertices
```

- **Per instance** (`SkinnedMeshGpu`): one `MeshVertex` buffer per frame slot (vertex + storage usage, device-local), a
  descriptor set per slot (source, palette, output), and a `MeshGpu` *view* that uses the slot's output as its vertices
  and the shared mesh's indices, colour/wind streams and surface ranges. Draw lists, shadow casters and picking hold the
  view, so the lit, unshaded, outline (`MaterialOverlay`/`NextPass`), object-ID, shadow (CSM, atlas, point cubes) and
  sub-viewport pipelines draw the pose unchanged, as will spatial shader materials. Skinned instances are not batched
  together (each has its own buffer).
- **Per mesh** (`MeshGpu.SkinSource`): a storage buffer of `SkinVertex` (64 B: bind position and normal with the UV in
  `w`, four joints, four weights), uploaded with the mesh.
- **Palette:** `SkinState.Update` builds `inverse bind × bone global pose × skeleton → mesh` per joint (row vectors) and
  the posed bounds (per-joint bind-space boxes transformed by the pose, merged: O(joints)); `MeshSkinner` writes three
  float4 rows per joint into a host-visible ring per `FrameSlot` (grown by doubling), the shader indexes it with a
  push-constant base.
- **Frame order:** `RenderServer.SkinMeshes()` runs right after `BeginFrame`, before `OnShadowPass`; the upload queue's
  buffer barrier includes the compute stage, so a mesh uploaded this frame is ready.
- **Motion vectors** (ADR 0163): the prepass draws skinned surfaces with `Mesh/MeshDepthSkinned.vk.vert`, which reads last
  frame's skinned vertices at binding 5 (the previous slot's buffer; this frame's when the instance was not skinned
  then), so limbs get their own velocity for TAA and motion blur.
- **Cost:** 32 B × vertices × 2 slots per instance, one dispatch per instance. 12 characters of ~6 000 triangles (and up
  to 192 in a sweep) run at the 120 Hz display cap on an M5 in Release (`skinned-crowd`).

## Import

`ModelImporter` (Assimp; [Asset pipeline](../assets/asset-pipeline.md#models)) turns rigs into the nodes above (ADR 0208):

- **Bones** are the nodes a mesh's bones name, the nodes between them and their common ancestor, and mesh-less subtrees
  under them. The ancestor's parent (Blender's armature node) becomes the `Skeleton3D`; bone nodes leave the node tree;
  other nodes under bones become `BoneAttachment3D`s.
- **Skinned meshes** move under the skeleton (identity transform, `Skeleton = ".."`) with a `Skin` of their bones'
  offset matrices; four weights per vertex (`LimitBoneWeights`), normalised. FBX pivots are not preserved.
- **Clips** become `Animation`s named after the actions (Blender's `Armature|` prefix removed) in an `AnimationLibrary`
  on an `AnimationPlayer` child of the model root. Channels that never leave their rest are dropped; with
  `optimizeAnimations` (default) keys that linear interpolation reproduces are removed.
- **Loop modes and events:** a `-loop`/`-cycle` name suffix loops a clip; glTF animation `extras` (`"loop": true`,
  `"events": { "HammerFist": 0.42 }` or `[ { "name": …, "time": … } ]`; Blender writes an action's custom properties
  there with *Include → Custom Properties*) override it; the `.mfmeta` `clips` list overrides both and covers FBX:

```json
{ "importer": "model", "settings": { "scale": 1, "importAnimations": true, "optimizeAnimations": true,
  "clips": [ { "name": "run", "loop": "Linear" }, { "name": "swing", "events": [ { "name": "HammerFist", "time": 0.4 } ] },
             { "name": "Jump", "rename": "jump_start" } ] } }
```

- The importer's `scale` applies to the model root, so skeletons, skins and clips scale with it.
- Silk.NET's key structs are larger than the bundled Assimp's (`mInterpolation`); the importer detects the native key
  stride from the key times and reads through it.

## Editor

The nodes and resources are registered like any other: inspector rows for every `[Export]` (bone arrays, the skin,
libraries), icons (`bone` for `Skeleton3D`/`Skin`, `link` for `BoneAttachment3D`, `player-play` for `AnimationPlayer`,
`movie` for `Animation`), semantic property icons (`BoneName`, `Libraries`, `SpeedScale`, `LoopMode`), and node warnings
for a skinned mesh without its skeleton, an attachment outside a skeleton or naming no bone, a player without
animations, root motion that is not on the physics step or names no skeleton or bone (`RootMotionTrack` has the
`run` icon, `RootMotionBone` `bone`, `RootMotionVertical` `arrow-up`), and transform tracks that move a `StaticBody3D`
or a body outside the physics callback. Skinned meshes draw (and pick) posed in the editor's views.

### Animation panel

![The Animation panel](../images/editor-animation.png)

Selecting an `AnimationPlayer` adds an **Animation** tab to the bottom dock (Output | Profiler | Tile Map | Animation);
the pin keeps the panel on that player while other nodes are selected for keying. Code:
[`MainframeEngine.Editor/Src/Animation/`](https://github.com/Mainframe-Games/mainframe-editor/tree/main/MainframeEngine.Editor/Src/Animation) (`AnimationEditor` the model,
`AnimationPanel` the RmlUi panel over `Assets/Editor/animation.rml`, `AnimationTimelineCanvas`), the undo actions in
`Undo/AnimationActions.cs`, the shared timeline in [`Src/Timeline/`](https://github.com/Mainframe-Games/mainframe-editor/tree/main/MainframeEngine.Editor/Src/Timeline).

- **Header** (icon buttons with tooltips): play from start, play/pause, stop, the playhead; the animation picker, new
  (into the player's default library, created when missing), duplicate, rename, delete; length − / +, loop mode (one
  button cycling none / linear / ping-pong), snap to the step, frames on the ruler; add a method track or an audio track
  for the selected node; zoom; pin.
- **Track list:** a row per track with its kind's icon and `path · property`, and buttons for interpolation (nearest /
  linear / cubic), loop wrap, enable and remove.
- **Timeline:** the seconds (or frames) ruler (click or drag to scrub), keys as diamonds (selected blue), method keys
  labelled, audio keys as clips, the area past the length shaded. Click selects (Shift/Cmd adds), drag moves keys
  (snapped), drag on empty space draws a rubber band, double-click a row inserts a key: the current value, the audio
  player's stream, or a method picked from the node's `[AnimationMethod]`s. Wheel scrolls, Cmd/Ctrl+wheel zooms
  around the mouse. Delete removes the selected keys; K keys the selected 3D nodes' transforms.
- **Key row:** the selected key's time, its value per component (X/Y/Z coloured) and its easing.
- **Inspector key buttons:** while an animation is edited, every animatable inspector row gets a `key` button that
  inserts the current value at the playhead, creating the track: `Position`/`RotationDegrees`/`Scale` of a `Node3D`
  make transform tracks, other rows value tracks.
- **Preview:** the scene is in edit mode, so the player does not process; the panel poses it with
  `Seek(t, update: true)` (scrub) or each frame while playing (looping by the loop mode). Method and audio keys do not
  fire in the editor. Before the first preview the panel records the values the animation touches and puts them back on
  Stop, when the edited player changes, and around every save, so saved scenes hold authored values, never a preview
  frame (Godot's `RESET` animation is not needed).
- **Instanced models** (G1.18): selecting an instance (an imported model, a sub-scene) whose scene has an
  `AnimationPlayer` shows that player in the panel **read-only** (a lock and the scene's name in the header): its clips,
  baked ones from linked libraries included, play, scrub and loop, and nothing is edited (no history, no key buttons, the
  edit controls hidden). They belong to the model and its libraries: change them with `mfe anim bake` or by opening the
  scene. When a library changes on disk ([Editor → Files changed on disk](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/editor.md#files-changed-on-disk)) a running
  preview restarts from its time on the new keys.
- **Undo:** every edit (keys, tracks, animation settings, library changes) is one step in the scene tab's history
  (`AnimationEditAction` snapshots the animation's tracks, `AnimationLibraryAction` the library); a key drag is one step,
  Esc cancels it.

The timeline component is shared with the song editor: `TimelineZoom` (scroll, pixels per unit, `X`/`TimeAt`,
`ZoomAround`), `TimelineSnap`, `TimelineRuler` (adaptive steps, cached labels), `TimelineHost.Place` (sizes the canvas
`SubViewport` and publishes it) and `TimelineCanvasBase` (ruler, shaded regions, playhead).

## Humanoid map (G1c)

The first step of [animation authoring](../proposals/animation-authoring.md) (G1.12, ADR 0281), in
`MainframeEngine/Src/Animation/Humanoid/`. It describes any humanoid `Skeleton3D` in one canonical space, so later steps
(the pose baker, `mfe anim describe`, checks, the editor's sliders) speak one set of angles on every rig.

- **Canonical space:** Y up, +Z forward, +X the character's left; the canonical T-pose is the reference.
  `HumanoidBone` is VRM 1.0's humanoid set (55 bones); `HumanoidBones` gives each one's parent, side, mirror, direction
  and joint axes, and which are required (hips, spine, head, and per side the three leg and three arm bones; VRM's set).
- **Angles:** `JointAngles` (`Flex`, `Abduct`, `Twist`, degrees), composed intrinsically twist → abduct → flex about the
  bone's joint axes; right-side axes mirror the left ones, so equal numbers are equal motions on both sides; hinges
  (lower legs, lower arms) flex only. `HipsPose` is an offset in metres plus yaw/pitch/roll. `HumanoidPose` holds a whole
  body; `HumanoidLimits` the range of every component; `HumanoidPoses` the named poses (`tpose`, `stand`, `rest`).
- **`HumanoidMap.Detect(skeleton, overrides, out report)`:** names first (prefixes such as `mixamorig:`, `DEF-` and
  `J_Bip_?_` stripped, side tokens split off, tables for VRM/VRoid, Mixamo, Unreal, Blender/Rigify and generic names;
  numbered spines become Spine/Chest/UpperChest by depth; twist, IK, roll and end bones are skipped), then the skeleton's
  shape for what names miss (the hips have two similar chains down and one up; the arms branch where two similar chains
  go sideways), then the `.mfmeta` `humanoid` overrides
  ([Asset pipeline](../assets/asset-pipeline.md#humanoid-map-overrides-g1c)). The `HumanoidMapReport` lists each entry's source
  and confidence, unmapped rig bones, missing required bones and notes.
- **`HumanoidRig(skeleton, map)`:** binds a map to the rest pose. The character frame comes from the rest (ankles to
  hips is up, right to left upper leg is left), so rigs facing any way, in any unit, map the same. Upper and lower legs
  and arms are straightened to the T-pose by a shortest-arc rest correction (an A-pose rig takes the same angles as a
  T-pose rig); every other bone keeps its rest relation to its parent, so feet stay flat and the torso keeps its
  posture. `ToBoneRotation`/`FromBoneRotation` convert one bone; `ApplyPose`/`ReadPose` a whole body (canonical bones
  the rig lacks pass their rotation on to the next mapped bone); `RestKind` (T, A, other), `RestArmAngle`,
  `Proportions` (metres) and `MetresPerUnit` describe the rig. `ApplyPose(pose)` and `ReadPose(into)` allocate nothing
  (scratch owned by the rig), so a gait can run them every frame (G1g.1).
- **Bones without a node ([ADR 0401](../../memory/decisions/0401-clips-are-made-on-bones.md)):** `new HumanoidRig(rig.CreatePose(), map)` binds the bones of a
  `Rig`, as entities have them, and `HumanoidRig.Pose` is the pose it reads and writes. The authoring tools (baker, edits,
  describe, checks, motion databases, BVH import) work on that pose, so a clip bakes to the same keys either way.
  `ModelImporter.ImportEntities(path)` gives a tool the model's entities, its `Rig` and its clips.
- **Rigs of nodes (G1g.1):** `HumanoidRig(jointsRoot, map, legEndOffset)` binds a humanoid made of `Node3D` joints with
  no `Skeleton3D` (MOTH's robots, #347): the map's names are node paths from the root, the joints are the mapped nodes
  and their ancestors, and the rest pose is their local transforms at construction. Hips and both upper and lower legs
  are required. A leg with no foot node ends at a virtual joint `legEndOffset` from its lower leg (lower-leg local space;
  default the upper leg's length along the hip-to-knee direction), which takes no writes. Whole-pose writes set only
  mapped joints, so an unmapped ancestor (a game's body node, its bob or crouch) stays the game's. `JointsRoot`,
  `GetJointNode` and `GetJointGlobalPose` read the joints; `Skeleton` and `Pose` throw on such a rig, so the skeleton-only
  authoring tools (baker, describe, checks) refuse it. `HumanoidMap.Detect(jointsRoot, overrides, out report)` detects
  one: the joints are the descendants whose type is exactly `Node3D` (meshes and bodies hung on them are not), names are
  matched on each node's own name, legs may end at the knee, and a rig with no toes to tell is taken to face −Z (a
  `Node3D`'s forward; skeletons are taken to face +Z, glTF's).
- **Singularity:** at abduct ±90° (an arm straight up from the T-pose) twist and flex share an axis; reading the angles
  back then gives twist 0.

## Procedural locomotion (G1g)

`ProceduralLocomotion3D` (`Scene/Nodes3D/ProceduralLocomotion3D.cs`, proposal
[procedural-animation.md](../proposals/procedural-animation.md), plan `memory/plans/` G1g) walks a humanoid with no walk
clips: a child of a `CharacterBody3D` (`Body`, default the parent) that reads the body's motion and writes the legs,
pelvis, spine, head and arms through a `HumanoidRig`. The rig is a skinned `Skeleton3D` (`Skeleton`) or `Node3D`
joints (`JointsRoot` plus the "Joints" paths, which override detection; `LegEndOffset` for legs that end at the knee).
A rig it cannot use sets `ConfigurationWarning`, logs it once and does nothing.

- **Gait:** `GaitStyle` resources (`Styles`; the four built-ins `walk`, `run`, `sneak`, `limp` are made in code) give
  cadence, stride, duty factor, swing height, lean, arm swing and turn limits as curves of speed over leg length;
  `GaitCore` (`Animation/Procedural/`) advances the phase clock and the per-foot timing (G1g.1b). `Request(name)`
  picks a style; with `AutoGait` it moves to the next faster or slower style with hysteresis (never to `limp`). The
  phase carries across a change, so walk to run has no pop.
- **Feet:** each foot lifts when its timing says swing, flies on an arc (`SwingHeight·sin(π·t)`) to a landing beside
  where the hips will be at its mid-stance on the body's current arc (`GaitCore.PredictLanding`: velocity and yaw rate
  held), re-aimed while it flies, and plants where a ray down finds the ground (the body's collision mask, the body
  excluded), aligned to the normal. A run lands nearer, 80 % as far ahead. A swinging foot keeps to its own side of the
  body (in a sharp turn the straight line from lift-off to landing passes inside it). A planted foot does not move.
  Standing, the feet step back under the hips one at a time, each turn capped at `TurnStepAngle`, a turn's first step
  with the foot on its side; a `TurnTo` of 135° or more is a half turn ([Switches and turns](#switches-and-turns)).
  Signals: `FootPlanted(foot, position, normal)`, `GaitChanged(style)`, `Stopped`, `Arrived`, `Blocked`
  ([Steps and stairs](#steps-and-stairs)).
- **Body:** the pelvis sits at the height both legs reach (planted feet are a hard limit, the swing foot's ground a
  soft one, smoothed), leans into acceleration and turns, and swings yaw, pitch and roll with the phase. The legs are
  an analytic two-bone solve with the knee towards the foot's forward; the spine and chest split the counter-twist, the
  head holds level; the arms swing against the legs.
- **Driving the body:** with `DriveBody` the node owns the body's horizontal velocity: `SetDirection`, `SetSpeed`,
  `TurnTo` and `MoveTo(point, stopDistance)` (slows to arrive, fires `Arrived`) steer it within the style's
  `Acceleration`, `Deceleration` and `TurnRate`, and the body turns on the spot first when the goal is behind it. The
  game still adds gravity and calls `MoveAndSlide`. Without it the node follows whatever moves the body.
- **Sharing a rig:** `WriteMask` (`LocomotionParts`: `Legs`, `Pelvis`, `Spine`, `Head`, `Arms`) and `Weight` limit the
  writes; the masked parts keep what the game or an `AnimationPlayer` wrote this frame (`HumanoidRig.ApplyPose(pose,
  mask, weight)`, internal: unwritten joints keep their current local rotation, written ones blend from it). `HurtLeg`
  picks the leg `limp` favours: shorter stance and a lower, shorter step on it.
- **Order:** physics drives the body in `OnPhysicsProcess`; the pose is solved in `OnProcess` (`ProcessPriority` 900,
  after game nodes) from the body's interpolated render pose; with `UseJobs`, the whole crowd's at the first walker's turn
  ([Crowds](#crowds-g1g2d)).

The Demo's Animation › Procedural Walk scene (`Examples/Demo/Demo/Src/ProceduralLocomotion/`) has four skinned
characters (walk with stops, limp, run, and a walk over a flight of stairs) and a box robot of `Node3D` joints walking
routes with `MoveTo` over a 15° hill, a field of ridges and the stairs (the climber). The walker waves on every other
leg of its loop: a `wave` clip baked with `PoseBaker` plays on an `AnimationPlayer`, and the walker hands it the arms
through `WriteMask`. The robot looks at the camera. The `procedural-walk` render test has a walker
on a ramp, the robot on the flat and a climber on stairs, its planted soles checked on their treads.

### Feet on the ground

A foot is a rocker, not a plank. Each foot's heel (under the ankle by the ankle's rest height) and ball (the toes joint;
1.2 ankle heights ahead when a rig has no toes) are measured from the rest pose, and the foot's pitch turns it about
one of them: toes up about the heel at heel strike, heel up about the ball from heel-off to toe-off. The roll lifts the
ankle (`FootTarget` includes it), so the leg solve reaches a rolled foot where its toes or heel stay on the ground.

- **Heel rise:** a planted foot rolls onto its ball once the solved ankle would pass its working dorsiflexion (12°, more
  uphill): the heel rises as the body passes over the foot instead of the knee folding. Out of reach (a long step, a
  drop), it rolls on the heel ahead or the ball behind, up to 25° and 45°; the pelvis height allows those rolls but never
  sits higher than a straight leg would.
- **Continuity:** a lifting foot leaves the ground at the pitch it rolled to and takes the swing's pitch over the first
  third of the swing; no foot's pitch changes faster than 600°/s. The swing's knee bend comes in as `sin²`, so a
  straight trailing leg does not fold at lift-off, and a swinging knee bends at most 900°/s (the leg is aimed at its
  target at that bend: a leg left outstretched by a turn folds over a few frames).
- **Twist:** while walking, a planted foot more than 30° off the body's facing (a sharp turn) pivots about its ball to
  30°; a landing foot points along the travel but at most 30° from where the body will face. Up on its ball a foot's
  twist is held to the ankle's range. A swinging foot stays within the ankle's ranges; a planted one lies on the ground.
- **Flight:** in a run's flight (both feet up, duty factor under 0.5) the hips follow a projectile arc from take-off over
  what is left of the leading foot's swing.

### Switches and turns

Discrete switches go through an `Inertializer` (`Animation/Procedural/`, G1g.2; Bollo, GDC 2018): at the switch the
difference between the pose that was showing, carried on by its velocity, and the new pose becomes a per-channel offset
(every joint angle, the hips' offset and angles) that a quintic takes to zero over `BlendTime` (0.25 s) with no
overshoot. Only the new pose is evaluated; it allocates nothing. The node starts one on a start, a stop, a style
change, `Enabled` turned back on and parts added to `WriteMask`. The legs and pelvis are solved to feet that never jump,
so a gait switch leaves them out (an offset there would slide a planted foot); parts the node takes over from another
writer (an `AnimationPlayer`, game code) blend from what the rig shows, legs included. A `Weight` change eases in over a
quarter of `BlendTime`.

- **Layers (G1g.2c):** parts out of `WriteMask` belong to another writer, such as an `AnimationPlayer` playing an
  upper-body clip over the gait (the player runs first, at priority 0). While any part is out, the node reads that
  writer's pose each frame before its own write. Parts taken back start from the other writer's pose and velocity.
  Parts handed back (dropped from `WriteMask`) blend the other way: a second inertializer, from the pose the node showed
  (carried on by its velocity), adds its decaying offset to what the other writer wrote each frame until `BlendTime`
  ends. A handed-back joint nobody writes keeps its target rather than gaining the offset twice: its rotation is
  compared with the one the hand-off wrote.
- **Look-at (G1g.2c):** `LookAt(Vector3?)` turns the head towards a world point (null: back to the facing), and
  `LookAtWeight` (0–1) scales it. Not `Node3D.LookAt(target, up)`, which turns the node. Head, neck and chest share the
  turn left between the gait's head and the point: half to the head, 0.3 to the neck and 0.2 to the chest. Each is
  clamped to its `HumanoidLimits`, and what one cannot take goes to the others, the head first, so a point behind is
  as far round as the joints go. Unmapped joints take no share. A rig without a chest turns its spine instead, so a rig
  of nodes with only a spine and a head turns those. The look eases in and out over twice `BlendTime` and follows a
  moving point at up to 300°/s.

- **Starts:** the first foot to step is the one away from the direction of travel (moving to the left of the facing:
  the right foot), straight ahead the one further behind.
- **Turns on the spot:** a `TurnTo` steps first with the foot on the turn's side. From 135° it is a half turn in two
  pivot steps: that foot steps 90° while the standing foot pivots on its ball with the body (at most 10° behind it), then
  the other foot; the body turns under 180°/s (each step 2.2 step durations).
- **Turns at speed:** the walk's 90° turn passes the checks on both test rigs: landings on the arc, swings kept to
  their side and the knee's rate keep the hips inside their ranges.

### Steps and stairs

G1g.2b. A style's `StepHeight` (35 cm at the reference leg length, scaled with the leg; `limp` 20 cm) is how high it
steps; with `DriveBody` the node sets the body's `CharacterBody3D.MaxStepHeight` to it, so the capsule climbs and snaps
down what the feet do ([physics](../physics/physics.md)).

- **Landings on treads:** a landing whose heel and toe tip (0.3 and 1.35 ankle-to-ball lengths behind and ahead of the
  ankle) are not on the plane under the ankle has the edge found between them (a few rays, bisected) and moves along the
  foot onto the nearer tread: the toe tip 1 cm short of a riser or the heel 1 cm past a nosing. The side is chosen until
  mid-swing, then kept, so the target does not jump late. A landing more than a step height above or below the standing
  foot comes back towards the body, 3 cm at a time, to the first spot within a step with its whole sole on its tread.
- **Swings over edges:** a swing to another height rises over its first 55 % and moves over the edge after; going down
  it moves over the edge by 70 % of the swing and drops in the rest. Its sole never goes below the ground under its heel
  and toe tip (4 cm past the tip in the air, none at touch-down), cleared by 3 cm at full lift plus what the foot's pitch
  as drawn (past the ankle's range, a trailing shin pitches it toes-down) drops the toes. A step up or down lands flat:
  no heel strike.
- **Pace:** on ground steeper than 1 in 5 over a leg length ahead or behind, the commanded speed is what a step rising
  60 % of `StepHeight` gives at the style's cadence. There and while the feet stand on different levels, a leash slows
  the body when its front planted foot is more than 0.55 of a leg behind (stopped at 0.85) or its back one more than
  0.5 (stopped at 0.72): steps a tread at a time never leave a leg out of reach or a hip past its range.
- **Pelvis:** a body that climbs or snaps down a step in one frame moves the rig at once, so the hips keep their world
  height and ease to the new one; they rise at most 1.2 m/s (a trailing leg let go at the top of a flight) and sink
  freely. A landing foot brings its hard limit in over the last 80 % of its swing, so the hips are down to a lower tread
  at touch-down. A planted foot ahead on a higher tread rolls onto its ball rather than pass the ankle's dorsiflexion.
- **A step too high:** with `DriveBody`, a ray at a step height (plus 3 cm) along the travel looks for a riser within the
  stopping distance plus half a leg; a chest-height ray that also hits means a wall, which `MoveAndSlide` handles. The body
  decelerates to stop 0.45 of a leg short of the riser, and `Blocked` fires once when it has stopped. It is cleared when
  the way ahead is free again.

`ProceduralStairsTests`: a 30 cm kerb is stepped up with no swinging foot below its top; six 17/28 stairs up to a 2 m
landing and down again keep every planted foot on its tread, move the hips less than 3 cm a frame and record a clip
that passes the checks against the stairs' ground; a 60 cm step stops the walk short of it with `Blocked` fired once.

### Shoves and staggers (G1g.3a)

`ApplyImpulse(impulse, position)` hits or shoves the character ([plan](../../memory/plans/2026-12-21-procedural-locomotion-g1g3.md)).
Its horizontal part over `Mass` (70 kg) becomes a push velocity the node adds to the body's driven velocity (with
`DriveBody` and a `CharacterBody3D`). `Balance` (`Animation/Procedural/`, pure math) treats the body as a linear
inverted pendulum on a leg as long as the hips are high: the push's capture point, where the weight would come to rest,
is the push over ω = √(g / h) ahead of the body. While it lies on the support of the planted feet (their contacts, and the
segment between two, grown by 10 cm) the feet catch the push and it decays at ω; outside it carries on (a quarter of
that) until a foot lands under it. So the feet step there: standing, the rest spots move by the capture offset, the foot
on the push's side steps first and stagger steps take 60 % of a standing step; walking, every landing moves by it. The
shove of the proposal (100 N·s on the chest from the side) puts the capture point 0.43 m out: a step or two, then the
walk goes on (`ShoveCausesAStagger`, on a skeleton and on the robot of nodes).

Above the hips a hit also bends the upper body away from it: the shove's speed change, scaled by the hit's height (none
at the hips, all of it at the shoulders), kicks a damped spring (7 rad/s, damping 0.55, at most 35°) whose bend goes to
the spine and chest. It peaks in about 0.2 s and settles within a second (`ShoveSwaysTheUpperBody`).

With `Simulator`, a `PhysicalBoneSimulator3D` on the skeleton, the upper body is an active ragdoll for `ReactionTime`
(1 s): a hit simulates the spine and every bone under it (a held body jointed to a simulated one would fight it), the
body nearest the hit takes 1.5 times the body's change of speed (it moves before the rest follows), and the simulator's
drives pull the bodies to the pose this node writes, sway included. Then they are held again and the node takes those
parts back through the inertializer, from the pose the rig shows (`ActiveUpperBodyTakesTheHitAndComesBack`). Local drives
alone sag under gravity (30° on the test rig): give the chest's body a `HoldStrength` (0.5) and the simulator a
`HoldStrength`. Put the bodies on a layer the character's capsule neither collides with nor masks. Robots of nodes
stagger and sway but have no simulated upper body yet.

### Falls and getting up (G1g.3b)

A push whose capture point lands more than a leg's length outside the planted feet cannot be caught by a step: with a
`Simulator` the character falls (`IsDown`, `Fallen`). Every bone simulates, the push goes to the bodies by height (the
feet keep their footing, the upper body goes over), and the drives and holds fade out over 0.3 s to a passive ragdoll.
The capsule stays where it stood. A hit on a lying ragdoll goes to the nearest body. After at least a second, once the
pelvis's body has been still (under 0.2 m/s) for 0.4 s, or after 4 s whatever it does, the character gets up
(`IsGettingUp`, `GotUpFromFaceDown`): it reads which way the chest faces, moves the capsule under the hips facing the way
it will stand (where the head lay face down, towards the feet face up), puts the ragdoll's bodies back where they lay
(they are nodes under the capsule and moved with it), holds them again and inertializes from the pose they show into
`GetUpMotion` (`Animation/Procedural/`). That is canonical key poses, eased: face down a push-up, hands and knees, a
kneel and up (2.6 s); face up sitting up, feet tucked under, a squat and up. The hips' height is fitted each frame so
the lowest part of the body (feet, knees, hands, pelvis, chest, head) touches the ground. At the end both feet plant at
their rest spots and the gait takes over (`GotUp`), walking on to any target it had. The tests check outcomes only: a 400 N·s shove knocks it down and it lies on the ground (`LargeShoveFalls`); standing,
it falls the way it is pushed; standing or walking, it gets up the way it lies, ends with both feet planted and its head
up, and the recorded get-up has no `spike` (`GetsUpFromFaceUpAndFaceDown`).

The fall does not depend on which foot is down: a capture offset more than 0.9 of a leg's length from the body is past
what a step reaches (100 N·s gives 0.43 m, so a healthy walker falls from about 200 N·s).

### Injury (G1g.3c)

Each leg has an injury from 0 to 1 (`GetInjury(foot)`). `Injure(foot, amount)` adds to it, and a hit below the hips
(`ApplyImpulse` at a point on a leg) injures the leg on that side by the impulse over 150 N·s. The `limp` style counts its
`HurtLeg` as at least its `Asymmetry` (0.6). Past `LimpInjury` (0.4) the character limps on its worst leg: `HurtLeg`
moves to it and the style switches to `limp`, through the inertializer. The leg on the side a push goes to takes it, and
an injured one braces less: the push fades up to 60 % slower, so the character staggers further towards the bad leg,
and the fall threshold drops by up to half. The same 100 N·s carries a limping walker further and longer than a healthy
one, and a smaller shove knocks it down (`InjuredCharacterStaggersTowardsTheBadLegAndFallsSooner`, which compares the
two over a sweep rather than at one impulse); a kick on the right shin makes a walker limp on it with no `spike`
(`LegHitStartsALimp`).

While a push is on, the gait follows the body's driven velocity rather than the measured one, and the feet aim at the
capture point at most 3 m/s faster than it moves: measuring the pushed body (whose rendered pose lags the physics step)
turned a standing character's heading towards the push and twisted its stepping knee, and a capture point that jumped
on a shove mid-swing snapped the swinging leg (`StandingStaggerHasNoPop`).

The Demo's Procedural Walk has the skinned characters on active ragdolls (built at run time by `ActiveRagdoll`: the ragdoll builder's trigonometry differs in its last digit between arm64 and x64, so a saved copy would not match the scene builder everywhere) and a `Shover`: a click shoves the character
under it away from the camera (150 N·s), on the chest to stagger it or knock it down, on a leg to hurt the leg.

#### Changes from the proposal

- The get-up is canonical key poses in code (`GetUpMotion`), not `mfe anim` clips shipped as content.
- No lean-past-a-limit trigger: the fall is the capture offset alone.
- Robots of nodes stagger and sway but have no ragdoll, so they do not fall.
- Injury is per leg on the node, not a separate resource; arms are not hurt.

### Crowds (G1g.2d)

Walkers with `UseJobs` (the default) update together: the tree's `LocomotionCrowd` (`Animation/Procedural/`, internal)
holds every walker that enters it, and the first of them to process each frame updates them all, at its own place in
the frame (priority 900).

1. **Main thread, per walker:** the level of detail, the body's motion and the style, with their signals (`Arrived`, `GaitChanged`, …).
2. **Job (marker `Locomotion: feet`):** `GaitCore`'s clock, the feet and their ground probes, five rays for
   a foot in the air ([ADR 0345](../../memory/decisions/0345-walkers-feet-on-the-workers.md)).
3. **Main thread, per walker:** `FootPlanted` and `Stopped`, so game code never runs on a worker. The walker then copies what the pose maths
   reads of the nodes: the rig's world transform, the facing, the body's height.
4. **Job ([Jobs](../engine/jobs.md)):** the pose maths of every walker, 8 walkers a chunk (marker `Locomotion: poses`): pelvis,
   legs, the feet's roll, spine, head, look-at and arms. On a skeleton it goes on to the inertializer, the write of the
   bones (`HumanoidRig.ApplyPose`) and their matrices (#367, ADR 0333), which a skinned mesh then only copies. It touches no
   other node, and its temporaries are on the stack. A batch of one chunk runs on the main thread, where it costs less
   than waking a worker.
5. **Main thread, per walker:** the inertializer and the writes of rigs made of nodes, and of a second walker on a skeleton that
   another walker of the frame wrote.

The poses are the same as with `UseJobs` off, each walker in its own `OnProcess`
(`JobsAndTheMainThreadWriteIdenticalPoses` compares every written joint of twelve walkers over 420 frames, on both physics libraries). A walker
with a `Simulator`, and every walker in the editor, updates on its own.

**Level of detail:** `Detail` (`LocomotionDetail`) follows the body's distance to its viewport's active camera, read
once a frame for the whole crowd. With no camera, every walker is `Full`.

| Level | Distance (default) | Work |
|---|---|---|
| `Full` | under `FullDetailDistance` (25 m) | every frame; a flying foot's landing re-probed each frame; the head held level |
| `Reduced` | under `ReducedDetailDistance` (60 m) | every frame; a landing probed once, at lift-off; the head not held level |
| `Far` | under `FarDetailDistance` (150 m) | every second frame, half the crowd each frame; flat ground at the body's floor (no probes, the climbing pace without rays); the planted feet's roll not searched |
| `Off` | beyond, or outside the camera's view beyond `FullDetailDistance` | the clock and the feet go on over flat ground; nothing is written |

A change of level is a switch through the inertializer, the legs and pelvis included (their ground and roll change).
Coming back from `Off` blends from the pose the rig still shows. A walker outside the view but within
`FullDetailDistance` stays `Full`: one just behind the camera would otherwise blend in from a stale pose as the camera
turns. A pushed walker is `Full` until the push is spent, so its catching steps get every frame and probed landings
(`AShovedWalkerIsFullDetailUntilThePushIsSpent`). Only a walker with a `Simulator` falls, and it is never in a crowd. `LevelOfDetailFollowsDistance` moves the camera across each threshold, counts a `Far` walker's writes (every
second frame) and checks that a walker coming back from `Off` has no `spike`.

### Motion databases (G1g.4a)

`MotionDatabase` (`Animation/Matching/`, plan [g1g4](../../memory/plans/2026-12-21-procedural-locomotion-g1g4.md)) is
the data motion matching will search: per frame at 60 Hz, a canonical pose (the hips and the body's joint angles,
fingers left out), each foot's contact (heel or toes low and still), and 27 features in the root's space: the root's
position and facing 1/3, 2/3 and 1 s ahead, both feet's positions and velocities, the hips' velocity. The root is the
hips on the ground, averaged over ±0.5 s (one stride), so the pelvis's sway and twist are not read as turns. Each
feature group is normalised by its spread and weighted (`MotionFeatureWeights`, Holden's defaults). The `.mfres` holds
the credit; the frames are a binary `.mfmotiondb` next to it (half floats, 211 bytes a frame: 100 k frames ≈ 21 MB).
`MotionDatabaseBuilder` samples clips on a skeleton rig and can mirror them left to right. `mfe anim motiondb build`
builds one from library clips (each checked first; a clip with errors is left out), `describe` prints it. Playback is
phase c. The recommended budget is about 21 MB per 100 k frames (about 28 minutes at 60 Hz), the owner's decision of
2026-12-21.

### Motion matching search (G1g.4b)

`MotionDatabase.Search(query, out cost, tag, skipFrom, skipTo, maxCost)` returns the frame whose normalised features are
nearest the query (squared distance), or −1. A tag keeps the search to its clips; `[skipFrom, skipTo)` leaves out the
frames around the one playing; `maxCost` is the cost of carrying on with the frame playing, so only a better frame is
returned. It allocates nothing and touches no node, so crowds can run it on the job workers.

`MotionSearch` (`Animation/Matching/`) is the kernel: brute force over the frames with 128-bit SIMD (SSE on x64, NEON on
arm64; a scalar path elsewhere), dropping a frame as soon as its trajectory part costs more than the best so far.
`MotionSearchBounds` adds Holden's acceleration: bounding boxes of the features over blocks of 16 and 128 frames, built
with the database; a block whose box is further than the best so far is skipped. Tests check that the bounded search
finds the same frame as the brute force (`SimdAndScalarAgree`), that a frame finds itself (`FindsItsOwnFrame`), tags and
skip ranges, and 0 B (`SearchingAllocatesNothing`).

Measured (`MotionMatchingBenchmarks`, Apple M-series, .NET 11; features drifting like recorded motion, the query a frame
with noise, the search starting from the carry-on cost as playback's will):

| Frames | Brute force | With block bounds |
|---|---|---|
| 10 k | 8.5 µs | 5.1 µs |
| 100 k | 90 µs | 36 µs |
| 500 k | 662 µs | 404 µs |

The budget is 0.1 ms at 100 k frames, one search every 0.1 s per character, so one character's search costs about
0.4 % of a frame's time at 60 Hz. Without a carry-on cost (the first search), 100 k frames take about 0.2 ms: the best
stays poor until the scan nears the answer, so little is skipped. A KD-tree was not needed.

### Matched playback (G1g.4c)

`ProceduralLocomotion3D.Database` opts a walker in to motion matching. While it moves in a style the database has
clips for (tagged with the style's name, or `MatchingStyle`), it plays the database:

- **Query.** Every `SearchInterval` (0.1 s; 1.5× at Reduced detail, 3× at Far) it builds a query from three things: the
  trajectory its intent asks for (the commanded velocity and facing, reached with a 0.3 s time constant, sampled at
  1/3, 2/3 and 1 s), where the node's own feet are and how they move, and the body's velocity.
- **Search.** It searches the style's clips, leaving out ±0.25 s around the frame playing. It switches only to a frame
  cheaper than carrying on by `SwitchMargin`, and never into a clip's last 10 frames; reaching a clip's end forces a
  search.
- **What the clip gives.** The pelvis's turn and tilt (relative to the clip's root), the spine, neck and head, and the
  arms. A hit's sway and `LookAt` still go on top.
- **What stays the node's.** The feet: planted where the probes find the ground, stepping onto stair treads, catching
  shoves. So hills, stairs and kerbs work with any database. Stride length is the gait's.
- **Timing.** The clip plays at the body's speed over its own (0.7–1.4×). A further ±30 % keeps its phase in time with
  the feet's clock; `MotionDatabase.GaitPhase` derives that phase from the stored contacts, with the left touch-down
  at 0.
- **Switches.** A switch of frames goes through the inertializer for the upper body. The pelvis carries a decaying
  offset instead, because the legs are solved under it and an inertializer offset there would slide the feet.
  Matching starts and stops by easing a weight over `BlendTime`.
- **Hand-offs.** Standing, staggering, reacting (`Simulator`), down after a fall, or in a style the database has no clip
  for, the walker is the procedural gait. An injury's limp counts as such a style unless the database has `limp`
  clips. It goes back to the database when the condition ends.
- **Cost.** Matching runs inside `BuildPose`, so a crowd's matching walkers search on the job workers. It allocates
  nothing (`MatchingCrowdAllocatesNothing`).
- **Read-outs:** `IsMatching`, `MatchedClip`, `MatchedFrame`, `MatchCost`, `MatchSwitches`.

Why the clock goes this way round: the first version moved the feet's clock to the clip's phase. A foot then stayed
down while the body walked off it, which slid the feet by 10–12 cm on flat ground and over bumps. Making the clip
follow the feet keeps them planted. Tests (`MatchedLocomotionTests`):

- the clip checks on a matched walk with a turn
- the feet on a ramp, bumps and stairs
- a left turn plays the left-turn clip, and a right turn its mirror
- a shove hands over to the gait and back
- an injury limps on the gait
- a database without the style's tag leaves every pose exactly the gait's
- 200 matched walkers allocate 0 B

The Demo's Procedural Walk has a matched walker, labelled, beside the labelled gait walker. It plays
`walker_motion.mfres`, a 457 KB database of 2,166 frames recorded off the walker itself (`mfe anim gait` at 1.1, 1.4
and 1.7 m/s, then `mfe anim motiondb build --tag walk --mirror`). It cannot look better than the walker. It shows
the wiring a game uses with captured data (`TheMatcherPlaysTheWalkerDatabaseWhileTheWalkerDoesNot`).

### Legs from the database (G1g.4f)

With `MatchLegs` (opt-in, off by default) the database drives the legs as well, and the procedural layer corrects
them.

**From the clip:**
- **Swing.** A swinging foot follows the clip's ankle: its height over the straight line from lift-off to landing, and
  its sideways path. These come from the clip's swing nearest the frame playing, sampled at the node's own swing
  progress, so they are zero at lift-off and at landing. A strut's high step, a shuffle's low one and a limp's swung-out
  leg come through.
- **Pelvis height.** The clip's pelvis height over its ground is put over the ground under the walker's lower foot.
  It is used where it is lower than the gait's (a crouch, a dip), by at most 4 % of the leg. Lower than that, a planted
  foot under the body bends past the ankle's range.

**From the node:**
- The step clock: the clip stays locked to the feet's clock, as in [Matched playback](#matched-playback-g1g4c). The
  clip only sets how uneven the clock's two steps are ([Uneven steps](#uneven-steps-g1g4g)).
- Planted feet stay locked.
- Landings are probed on the real ground. A step up or down keeps the gait's swing over the edge, because the clip's
  swing was over flat ground.
- Stride lengths come from the body's speed and turn.
- Reactions, injury and the Far level of detail go back to the gait, as with the upper body.

**Why it is opt-in.** Two reasons:
- Off, a walker keeps phase c's upper-body matching, which every database built off the walker is tuned for.
- A database recorded from the gait gains nothing in the legs, so leg styles are what the option is for.

#### Uneven steps (G1g.4g)

A limp is mostly its timing: one foot stays down longer than the other. With `MatchLegs` the clip's unevenness sets the
gait's own:

- **Measured.** When a database loads, each clip gets a step asymmetry from its contact marks
  (`MotionDatabase.StepAsymmetry(frame)`): the share of a cycle the right foot strikes later than half a cycle after the
  left. It is the median over the clip's clean cycles, at most ±0.2. It is 0 unless the clip has 8 clean cycles, half
  its cycles are clean, and the quartiles agree on the side. The file is unchanged, so older databases gain it too.
  `mfe anim motiondb describe` prints it per clip.
- **Applied.** The playing clip's value, times the match weight, is the gait's `GaitParameters.StrikeShift`. The gait
  core moves it at most 0.3 cycles per cycle, so a switch of clips never restarts a step.
- **Even on stairs.** While the walker slows for steep ground, or a step edge is ahead, the shift is 0. Uneven steps put
  toes into risers. A walker that follows another body (no drive of its own) does not know of stairs and keeps its
  uneven steps there.

Measured on 100STYLE: LimpRight's clips give +0.09 and +0.10, and Neutral, Old, Zombie and Strutting give 0. On a walk
at 0.6 m/s, LimpRight with `MatchLegs` had its left foot down 74 % of the time and its right 57 %; without, 67 % and
64 %.

**Mirroring.** `--mirror` adds each clip's left–right mirror under the same tag. For a one-sided style the search then
picks either side, and the walker limps on each leg in turn. Build such a style without `--mirror`:
`mfe anim motiondb build` warns when a mirrored clip's step asymmetry is 0.05 or more (`oneSidedMirrored` with
`--json`).

**Not carried:** the clip's cadence and time on the ground. The clip's contact marks never lift or land a foot. Two
tries at that slid:
- Feet lifting and landing on its contact marks: after a search switched clips, a foot planted under the old timing
  stayed down while the body walked off it (up to 0.2 m).
- The feet's clock eased towards the clip's phase: toes went 6–8 cm into stair risers.

#### Step length and strength (G1g.4h)

**Step length per leg.** A limp also takes a shorter step on one side. Each clip gets a step length asymmetry when the
database loads (`MotionDatabase.StepLengthAsymmetry(frame)`, printed by `mfe anim motiondb describe`): at each
strike, how far the landing ankle is ahead of the other one, as (right − left) / (right + left). It is the median over
the same clean cycles as the timing, at most ±0.6, and 0 unless half of them give a length. The file is unchanged.
With `MatchLegs` each landing moves along the travel, one foot ahead and the other back by the same distance, until
the gait's two steps differ as the clip's do. Uneven timing alone already makes the steps differ by twice the strike
shift, so only the rest is added.

**`MatchLegsStrength`** (0–3, default 1) scales the clip's leg style: the uneven timing, the step lengths, the swing's
height and side offset, and the pelvis drop. 1 is the clip as measured, 0 leaves the gait's own legs, and 2 or 3
exaggerate a style that reads too weakly on the walker. The default stays 1, so a walker changes only when a game
sets it. For 100STYLE's LimpRight, 3 read best in the owner's side-by-side check (2026-12-22); on flat ground the limits
below make 2 and 3 nearly the same.

**Limits** keep the feet planted and in reach at any strength:
- The strike shift stays within ±0.25 of a cycle. Above the clip's own value it also leaves the foot with the shorter
  swing no faster than 5.5 m/s over a stride, so a fast walk keeps the clip's unevenness and no more.
- A landing moves at most 0.18 leg lengths, and the longer step is at most one leg length (never shorter than the
  timing alone gives).
- The swing rises at most 0.35 leg lengths. Above 1 the extra height follows the gait's lift curve, so it is zero at
  lift-off and landing.
- The side offset is at most 0.2 leg lengths, and the pelvis drops at most 4 % of the leg, as at strength 1.
- Stairs, steep ground and a step edge ahead give even steps of equal length, as before. Above 1 the walker looks 1.7
  times as far ahead for the edge, because more uneven steps take longer to even out.

So the strengths saturate: on LimpRight at 0.6 m/s, 2 and 3 differ only a little (the table below).

Measured on 100STYLE's LimpRight (unmirrored; timing +0.09 and +0.10, length 0.00 on the short take and −0.31 on the
long one), four walkers at 0.6 m/s, flat ground then a 9° ramp:

| Walker | Foot down, left / right (flat) | Step, left / right (flat) | Foot down (ramp) | Step (ramp) |
|---|---|---|---|---|
| Upper body only | 64 % / 67 % | 0.26 / 0.26 m | 66 % / 65 % | 0.26 / 0.26 m |
| `MatchLegs`, 1 | 76 % / 55 % | 0.35 / 0.17 m | 76 % / 56 % | 0.34 / 0.17 m |
| 2 | 83 % / 48 % | 0.41 / 0.11 m | 84 % / 47 % | 0.41 / 0.11 m |
| 3 | 85 % / 47 % | 0.38 / 0.12 m | 90 % / 41 % | 0.43 / 0.09 m |

**Tests** (`MatchedLocomotionTests`):
- `LegStyleGrowsWithTheStrength`: on a database recorded favouring one leg, the difference in time on the ground and
  in step length grows from strength 0 to 1 to 2 and does not fall back at 3, with no slide and no frame in the air.
- The ramp, bumps, stairs, shove and 200-walker 0 B cases also run at strength 3.
- `MatchedLegsFollowTheClip`: a database recorded from a 0.22 m high-stepping gait, played by a default walker. With
  `MatchLegs` the swing reaches 0.20 m with no slide; without it, 0.10 m.
- Every phase c outcome also runs with `MatchLegs` on: the clip checks with a turn, a ramp and bumps, stairs, the shove
  handing over and back, and 200 walkers at 0 B on the job path.
- `StepAsymmetryIsMeasuredFromTheContacts`: a gait recorded favouring the right leg measures 0.08–0.2, its mirror the
  same negative, an even walk within ±0.02, a short clip 0, and a reloaded database the same.
- `MatchedLegsKeepTheClipsUnevenSteps`: on that database the left foot is down more than 15 % of the time longer than
  the right with `MatchLegs`, and within 4 % without; no slide. The ramp, stairs, shove and 0 B runs also use it.
- `GaitCoreTests.AStrikeShiftUnevensTheStepsAndNeverRestartsOne`.

### BVH import and retargeting (G1g.4d)

Motion capture arrives as BVH files. 100STYLE ships in BVH: 100 locomotion styles on a 23-joint XSens skeleton, at
60 fps, in centimetres. The engine reads BVH and retargets it onto any humanoid rig, which is how a game builds a
database from 100STYLE. The engine ships none of 100STYLE: a game downloads it and builds its own database.

- **Reading (`Animation/Import/BvhFile`).** `BvhFile` reads the hierarchy: joints, offsets, channels and End Sites. It
  also reads the frames. A joint's rotation channels apply in the order they are listed, each about its own axis
  (`Zrotation Xrotation Yrotation` is Rz·Rx·Ry). Position channels replace the joint's offset. `GuessScale` reads a
  skeleton over 10 units tall as centimetres. Damaged text throws `InvalidDataException` with the line number. The code
  has no dependency.
- **The skeleton.** `BvhImport.ToRig` makes a `Rig` of the joints at rest, in metres, and `ToSkeleton` a `Skeleton3D` of the same. `ToAnimation` turns
  the frames into a clip on that skeleton. `Map` gives the humanoid map. When every XSens joint is present, the map is
  `BvhImport.XsensMap`; otherwise names are detected. Name detection would misread XSens: its `RightShoulder` is the
  upper arm, its `RightHip` the thigh, and four `ChestN` joints all match "chest". `Chest2` has no canonical bone, so
  its rotation folds into `Chest3`'s.
- **Retargeting (`BvhImport.Retarget`).** Each frame is read as a canonical pose off the file's own skeleton
  (`HumanoidRig.ReadPose`) and written onto the target (`ApplyPose`). `LocomotionRecorder` records the result as an
  ordinary clip of the target, with root motion.
  - **Angles.** Joint angles carry over unchanged, so rest-pose differences cancel: a T-pose file plays on an A-pose
    model. Each angle is clamped to its `HumanoidLimits` range, because mocap toes twist and elbows overextend past it.
  - **Root.** The root's path is scaled by the ratio of hip heights.
  - **Ground.** The feet are set on the target's ground: the 5th percentile of each frame's lowest foot point is moved
    to the rest height. The 5th percentile, not the median, because a run's flight frames would lift the median.
  - **Contacts.** Foot contacts come from the clip, as for any database clip (`MotionDatabaseBuilder`).
- **`mfe anim bvh <file.bvh>`** retargets one take, or a window of it (`--from`, `--seconds`), into a library clip and
  runs the checks. The clip can then be checked, rendered and played like any other.
- **`mfe anim motiondb build`** takes `.bvh` files and folders alongside libraries.
  - **Styles.** A folder means every `.bvh` under it. `--styles Neutral,Old` keeps 100STYLE's `Style_XX.bvh` files of
    those styles. A take's tag is its style.
  - **Cuts.** A take is minutes long. Its check errors are cut out, with 0.25 s either side, and the pieces of a second
    or more between them are kept. Examples of errors: a one-frame mocap glitch, a toe through an uneven floor. The
    cuts are listed, and the build still succeeds.
  - **Credit.** A build that reads the XSens skeleton writes 100STYLE's credit (`BvhImport.Credit100Style`) unless
    `--credit` gives another.

What it gave on 100STYLE (Neutral walk, run, idle and turns; Old, Zombie, LimpRight and Strutting walks), on the Demo
character:

- **Checks.** Every take's 10 s windows pass with no errors. Foot slide warnings are 2–5 cm, from the change of
  proportions. Under matching the feet are the node's own, so these slides do not show.
- **Whole takes.** All 8 takes, mirrored, came to 132,110 frames: 26 MB, 36.7 minutes. That is within the 21 MB per
  100,000 frames budget. Seven cuts of about half a second each were made.

Tests: `BvhImportTests` and `MfeCliTests.BvhTakesRetargetIntoLibrariesAndDatabases`. They use our own 4-frame XSens
fixture (`Tests/MainframeEngine.Tests/Animation/Import/Fixtures/xsens_fixture.bvh`) and takes generated from it. They
cover:

- channels, Euler order, centimetres and errors
- the XSens map
- angles kept on an A-pose rig
- clamping and root scale
- feet on the target's ground
- style filters, cuts and the credit

### Using 100STYLE (G1g.4e)

100STYLE (Ian Mason et al.) is the motion capture the engine is set up to use. It has 100 locomotion styles,
each with forward, backward and sideways walks and runs, idles and turns. It is BVH at 60 fps on an XSens skeleton,
about 1.5 GB in all, under **CC BY 4.0**: games may ship it, commercial ones included, if they give the credit.
**The engine ships none of it.** A game downloads it, builds its own database, and commits only the built database.

1. **Download.** Go to https://www.ianxmason.com/100style/. You can take the whole BVH zip, or per-style files such as
   `Neutral_FW.bvh`, about 5 MB each. The files are named `Style_Type.bvh`. Types:
   - `FW`, `BW`: forward and backward walk
   - `FR`, `BR`: forward and backward run
   - `SW`, `SR`: sideways walk and run
   - `ID`: idle
   - `TR1`–`TR3`: turns
   Keep the download outside the game's repository.
2. **Build.** Run this in the game's project:
   ```
   mfe anim motiondb build <100STYLE folder> --styles Neutral,Old --model Assets/Characters/hero.glb \
     -o Assets/Characters/hero_motion.mfres --mirror
   ```
   It retargets each take onto the model ([BVH import](#bvh-import-and-retargeting-g1g4d)), cuts out check errors,
   tags each take with its style and writes 100STYLE's credit into the database. To try one take first, run
   `mfe anim bvh <file.bvh> --model … -o <library>`, then `mfe anim render` on the clip.
   `mfe anim motiondb describe` prints the frames, clips, size and credit.
3. **Play.** Set `ProceduralLocomotion3D.Database` to the database. Set `MatchingStyle` to the style's name, for
   example `Zombie`. Give the gait style the take's walking speed (`GaitStyle.DefaultSpeed`), because the trajectory
   the walker asks for has to exist in the data. Neutral walks run at about 0.8 m/s and runs at about 1.4 m/s on the
   Demo character, which is smaller than the actor.
4. **Credit.** Ship the line **"The 100STYLE Dataset - Ian Mason"**, with a link to
   https://creativecommons.org/licenses/by/4.0/, in the credits or the licences screen. `MotionDatabase.Credit` holds
   it.

**Size.** A frame takes about 210 bytes: about **21 MB per 100,000 frames**, which is 28 minutes at 60 fps. All 8
takes we tried came to 132,110 frames and 26 MB, mirrored: Neutral walk, run, idle and turns, plus the Old, Zombie,
LimpRight and Strutting walks. Take the styles a game needs. One style's `FW`, `FR`, `ID` and `TR1`, mirrored, is
about 30,000 to 50,000 frames.

**Search cost.** On the 132,110-frame database (Apple M5, Release):

| Search | Median | p95 |
| --- | --- | --- |
| Whole database | 0.57 ms | 1.3 ms |
| Neutral only (about 50,000 frames) | 0.14 ms | 0.53 ms |
| Zombie only (about 21,000 frames) | 0.06 ms | 0.28 ms |

The plan's budget is 0.1 ms a search, and real data misses it:

- Over the whole 132,110-frame database a search takes 0.57 ms, more than five times the budget.
- Within one style tag it takes 0.14 ms (Neutral) or 0.06 ms (Zombie).

**Search within a style tag**: give each walker a `MatchingStyle` (or a gait style named after a tag). An untagged
search of a large database costs a frame budget's worth when several walkers search on the same frame.

A walker searches every 0.1 s, so 50 matched Neutral walkers cost about 0.07 ms per frame on average. The block
bounds prune less on real data than on the synthetic benchmark, which needs 36 µs at 100,000 frames.

**Which styles suit locomotion.**
- Whole-body walks carry well. Tried: Neutral, Old, Zombie and Strutting. Untried, but the same kind: Proud,
  Depressed, Crouched.
- Under matching the feet are the walker's own, so a style that lives in the legs comes through only in the upper
  body and pelvis. Examples are LimpRight, HighKnees, Skip and the hops. With `MatchLegs` the clip's swing and
  pelvis height come through as well, and its uneven steps ([Uneven steps](#uneven-steps-g1g4g)). Build a one-sided
  style such as LimpRight without `--mirror`. Use the gait's own `limp` for an injury.
- Styles that leave the ground (TwoFootJump, Lunge) need the jump and landing the walker does not have.

**Tuning for mocap.** On real data costs run from 1 to 20 rather than the walker database's below 1, and the
default `SwitchMargin` of 0.1 switches on almost every search: 5 to 9 times a second. A margin of 2 to 3 brings it
down to about 3 times a second. The video walkers use 2.

### Recording and checking

`LocomotionRecorder` (`Animation/Procedural/`) records what the node writes into an ordinary `Animation`: rotation tracks
for every bone of a skeleton (bone tracks on its path) or every mapped joint of a rig of nodes (node tracks at
`root/joint`), and the hips' position and rotation with the rig's world motion since the first capture folded in, as a
G1c clip baked with root `Motion`. So `AnimationChecks` measures generated motion by the same rules as baked clips
(`LocomotionCheckTests`: a walk with a 90° turn and a stop passes with no findings on two rigs, one 1.3× as tall in
centimetres with an A-pose rest and VRoid names; its cadence is lower, by Froude scaling). It allocates; it is for tests
and tools. `mfe anim gait` records a clip on a model with it (the model stands on the floor, not on the capsule's
collision margin) and `mfe anim render` makes its contact sheet.

The checks' ground is flat unless `AnimationCheckOptions.Ground` gives it: the height at an X, Z of the clip's character
space, relative to the floor the clip starts on (G1g.2b). `ground`, contacts and `physics` then measure each foot against
the ground under it; `mfe anim gait` passes its course's. The `physics` check counts a foot on its heel as down (its heel is under the ankle along the
foot's up, by the rest ankle height), so a run's heel strike is not part of its flight.

### Costs

`ProceduralLocomotionBenchmarks` (one frame of 1, 100 and 1 000 skeleton characters walking a square, single-threaded
physics and each capsule's `MoveAndSlide` included; Release, Apple M5, short run): 12 µs, 0.54 ms and 7.5 ms, 5 to
12 µs a character, 0 B. The proposal estimated under 20 µs for the node alone. `ProceduralLocomotionAllocatesNothing`
gates 0 B on 100 walkers (half skeletons, half robots of nodes) walking, turning, running and stopping. The benchmark is
not in `baseline.json` yet (recorded on a quiet machine only).

G1g.2d gave the benchmark a `UseJobs` parameter (no camera: every walker `Full`). On a loaded Apple M5 (short run, after
G1g.2's stairs, whose step-up made each capsule's `MoveAndSlide` dearer), one frame of 1, 100 and 1 000 walkers takes
13.8, 800 and 22 500 µs on the main thread, and 13.8, 717 and 20 500 µs with jobs: about 20 µs a walker at 1 000,
0 B either way. Physics is most of it (about 16 ms at 1 000, on Jitter2 with one thread). Of the node's own 3–4 µs a
walker, the pose maths on the job is the smaller part; the feet's probes and the rig writes stay on the main thread.
`ProceduralCrowdAllocatesNothing` gates 0 B, on the main thread and on the workers, for 1 000 walkers on the job path
over 600 frames, with a camera in a corner of the crowd so all four levels of detail are in use.

#367 took the frame of 1 000 walkers with jobs down in three steps, measured on a 4-core cloud machine:

| Step | Frame | Of it the crowd's update |
|---|---|---|
| Before | 44 ms | 9.5 ms |
| Physics queries no longer go through every character that moved since the step (more than half of the frame) | 18.5 ms | 9.5 ms |
| The job writes the skeletons; a rig works out only the bones it has, not all 55 | 11 ms | 4.6 ms |

`LocomotionCrowdBenchmarks.Frame1k` measures the walking itself: 1 000 walkers whose bodies are plain nodes, so no character
controller is in the frame.

### Changes from the proposal

G1g.1 shipped as [the proposal](../proposals/procedural-animation.md) designed it (approved 2026-12-21), with these changes:

- The built-in styles are made in code (`GaitStyle.Create(Gait)`), not `.mfres` files under `Assets/Animation/Gaits/`:
  no content path to resolve, and a game saves its own.
- The leg solve is analytic in the node (law of cosines, knee towards the foot's forward), not `TwoBoneIk.SolveMid`.
- A planted foot out of reach is dragged in rather than given a catch-up step (`shortcut:` in the code; G1g.2).
- A rig the node cannot use reports through a `ConfigurationWarning` property and one log line.
- The Demo walks routes with `MoveTo` (a walker that stops, a limper, a runner, a robot) instead of following the mouse,
  so its screenshot is stable.
- Feet roll on heel and ball, with the heel rising on dorsiflexion and the ball pivot on sharp turns (above): the
  proposal pitched the foot about the ankle, which put the toes under the ground.
- The walk's `TurnRate` is 150°/s (proposal 240): faster turns drew the checks' root yaw-rate warning.
- The tall test rig is `SyntheticHumanoid` (VRoid names, A-pose, bone frames, centimetres scaled to 1.3×), not a
  committed asset.
- `footSlide` takes the lesser of the ankle's and the toes' slide (a rolling foot is not sliding).
- A skeleton rig takes a `Map` (tools pass the model's `.mfmeta` map); in a scene the names are detected.

G1g.2 ([plan](../../memory/plans/2026-12-21-procedural-locomotion-g1g2.md)) shipped with these changes:

- The `Inertializer` uses Bollo's quintic per channel, not a critically damped spring: it ends exactly at `BlendTime`.
  The pose a switch starts from is carried on by its velocity, so a switch that changes nothing leaves no offset.
- Gait switches leave the legs and pelvis out of the inertializer (an offset there slides a planted foot); parts taken
  over from another writer, and changes of level of detail, blend them.
- A half turn starts at 135°: two 90° pivot steps of 2.2 step durations each, under the checks' 180°/s root yaw rate.
- The run lands 80 % as far ahead as the walk; the `physics` check counts a foot on its heel as down.
- The walk's `TurnRate` stays 150°/s; the plan's 240°/s drew the checks' root yaw-rate warning.
- `AnimationCheckOptions.Ground` takes the clip's character-space X and Z, relative to the floor the clip starts on, not
  world coordinates.
- Stairs needed an engine addition: `CharacterBody3D.MaxStepHeight`, with perching on edges (the capsule could not
  climb a riser).
- `Blocked` fires only with `DriveBody`, for a step; a chest-height ray that also hits means a wall, the body's business.
- The look-at eases in and out over twice `BlendTime` and follows the point at up to 300°/s, rather than going through
  the inertializer: a moving point needs the same smoothing every frame.
- Crowds: a walker's gait state stays in its node rather than in a pool of structs. The pool is the tree's list of
  walkers, the first to process each frame updates them all, and the job touches only the node's own fields, never the
  Node API. `GaitCore` steps with the feet on the main thread (its timing decides lift-offs and probes); the job is the
  pose maths. Its temporaries are on the stack, so it needs no per-thread scratch. `UseJobs` defaults to true whatever
  `Jobs.WorkerCount` is: with no workers the job runs on the main thread, with the same poses.
- Level of detail: "outside the view" turns a walker `Off` only beyond `FullDetailDistance`. `Far`'s "no IK" keeps the
  analytic leg solve (the legs need it to be drawn at all) and drops the planted feet's roll search, its dearest part.

G1g.4 ([plan](../../memory/plans/2026-12-21-procedural-locomotion-g1g4.md)) shipped with these changes:

- **Feet.** They stay the node's, and the database gives the pelvis, spine, neck, head and arms. The plan locked feet
  from the stored contacts. The clip's clock follows the feet instead (above), because a foot following the clip slid
  10–12 cm.
- **Speed and cadence.** Strides are not warped. Playback runs at the body's speed over the clip's (0.7–1.4×), and a
  phase correction keeps the steps in time.
- **Legs.** By default a style that lives in the legs (a limp, a strut's knees) shows only above the hips. G1g.4f's
  `MatchLegs` adds the clip's swing, pelvis height and uneven steps. The feet still keep the node's clock.
- **Ground.** The BVH retarget grounds the feet at the 5th percentile and clamps angles to `HumanoidLimits`. Long takes
  have their check errors cut out rather than being left out whole.
- **Search cost.** The search costs 0.57 ms on a 132,000-frame database, against 36 µs on the synthetic benchmark,
  because the bounds prune less on real data. A walker filters by style, at 0.06–0.14 ms per search.
- **`SwitchMargin`.** It stays 0.1 for databases recorded off the walker. Mocap wants 2 to 3 ([Using
  100STYLE](#using-100style-g1g4e)).

## Pose scripts and baking (G1c)

G1.13 ([animation authoring](../proposals/animation-authoring.md#pose-script)), in `MainframeEngine/Src/Animation/Authoring/`.
A pose script is JSON: a few key poses in canonical angles, IK pins, arcs and a root mode; `PoseScriptParser.Parse`
reads it (every error with its JSON path, unknown properties rejected) and `PoseBaker.Bake` turns it into an ordinary
`Animation`. Scripts are input only: the keys are the truth.

- **Keys:** `t`, a named `pose` (the first key needs one; later keys start from the previous key), `hips`
  (`x/y/z/yaw/pitch/roll`), `joints` (any of `flex/abduct/twist` per bone; hinges flex only), `mirror` (left to right, or
  right to left where only the right is given), `ik` (`"pin"`, `"release"`, `{ "pos": [x, y, z] }` in character space,
  `{ "pos": [...], "pin": true }`: reach it, the foot or hand put down as at rest unless the key gives its angles, and
  hold it like a pin; G1.19, for landings on exact spots) and `ease` (`linear`, `in`, `out`, `inOut` or a number: the
  `Transitions` value of the segment **after** the key).
- **Root:** `inPlace` (default) keeps the keys' hips offsets and ignores arcs, with a note; `motion` keeps horizontal
  offsets and adds arcs, for root motion with `RootMotionBone` = the hips (`PoseBakeResult.HipsBone`).
- **Arcs** add `4k·u(1−u)` to the keyed hips height between `from` and `to`: `k = g·T²/8` from the project's gravity, or
  solved so the apex is `height` above take-off (a note when that is more than 25 % off gravity's apex).
- **IK** (`TwoBoneIk`): the knee or elbow stays in the plane of the hip or shoulder, the target and the pole (knees
  forward, elbows back, turned with the upper bone's current pose), each bone turns by the shortest arc so the authored
  twist is kept, a target out of reach straightens the limb towards it (noted). A pin holds the effector's position and
  rotation from its key through its `release` key (the effector leaves its spot after that key; G1.15's checks found the
  legs snapping straight when the release key dropped the pin first).
- **Keys written:** at the script's times, a cubic `Rotation3DTrack` per mapped bone that leaves its rest (and every IK
  chain bone), a `Position3DTrack` for the hips; quaternions kept in one hemisphere. A 60 Hz pass then samples the clip
  as played (`ClipSampler`) and adds a key to the IK chain (or the hips) at the worst sample where a pin slides or an arc
  misses by more than 1 cm, until none does; a pin out of reach is noted rather than chased.
- **`Animation.BakedHash`** is `AnimationHash.Compute` of the keys written. `PoseLibrary.Write` puts the clip into a
  library `.mfres` (created as the default library) and replaces a clip of that name only when it is an untouched bake,
  or when told to (`replace`), so hand fixes are never overwritten by accident; it links the library in the model's
  `.mfmeta` `libraries` ([Asset pipeline](../assets/asset-pipeline.md#linked-animation-libraries-g1c)), changing nothing else there,
  and notes when the baked clip hides an imported clip of the same name.

## Describe and edit scripts (G1c)

G1.14 ([animation authoring → Edits](../proposals/animation-authoring.md#edits-keys-are-the-truth)), in
`MainframeEngine/Src/Animation/Authoring/`. After a bake the keys are the truth: an agent reads a clip back in canonical
terms and changes it with an edit script on top of its current keys, hand fixes included.

- **Key times** of a clip are the union of its transform tracks' key times on the skeleton, merged within 1 ms
  (`ClipDescriber.KeyTimes`); `TrackKeys` sets or inserts keys (a new key takes the ease of the segment it splits;
  quaternions stay in one hemisphere), shared with the baker's refinement.
- **`ClipDescriber.Describe`** samples the clip (`ClipSampler`) at its key times, or chosen ones, and reads the pose with
  `HumanoidRig.ReadPose`: the hips, every mapped bone's `flex/abduct/twist`, and per foot and hand its position in
  character space (`HumanoidRig.ToCharacterSpace`, the space of IK `pos` targets), its height above the ground (the rest
  pose's lowest foot or toe) and contact (within 2 cm). A time keyed by only some tracks lists those bones (refinement
  and hand-placed keys); a time keyed by none is sampled; the ease is the most common one among the tracks keyed there.
  `ClipDescription.ToText()` prints it for people and agents (non-zero angles only); it also says whether the clip is an
  untouched bake, a bake changed since, or not baked, and lists tracks on unmapped bones.
- **Edit scripts** (`PoseScriptParser.ParseEdit`, `IsEditScript`; errors with JSON paths like pose scripts): `model`,
  `library`, `base`, `name` (default: the base; another name writes a variant) and `edits`, each with `t` (an existing
  key time, or any time with `"insert": true`) or `range: [from, to]` (every key time in it), and any of `hips`, `joints`
  (values `20`, `"+=5"`, `"-=10"` or `"*1.3"` per component), `mirror`, `ease`, `ik` and, with a range, `arc`.
- **`PoseEditor.Apply`** works on a copy of the base. Each edit solves its keys on the clip as it was before that edit:
  the named bones (and their mirrors) take the changed angles; nothing else is written, so other tracks, key times,
  counts and eases stay. A bone keyed where its track has no key gets one there; a bone with no track gets one keyed at
  the edited times and the clip key times just outside them, so the change stays local. Unmapped bones are errors.
- **IK in edits:** `"pin"` holds the foot or hand where the clip had it before the edit (its rotation too, unless the edit
  names the end bone); `{ "pos": [x, y, z] }` reaches a character-space target. The chain is re-solved at the edited
  times, then over the whole planted span around them (adjacent key times where the effector was at the same spot) at
  60 Hz: chain keys inside it are re-solved and refinement keys added where it slides more than 1 cm.
- **Arcs:** `{ "range": [a, b], "arc": { "height": "*1.3" } }` measures the hips' apex above take-off (60 Hz) and scales
  the hips keys inside the range along the up axis, above the take-off-to-landing line, until the new apex is reached
  (within 1 cm, or a note says how far it got). It needs a hips position track with keys inside the range.
- **`BakedHash`:** an edit of an untouched bake stores the new hash (still untouched: no person's work in it); an edit of
  a hand-edited or hand-made clip keeps its old hash, so a later full re-bake still refuses without `replace`.
  `PoseLibrary.Read` loads a clip (errors list the library's clips); `PoseLibrary.WriteEdit` writes over its own base
  always and guards a variant like a bake.

## Checks (G1c)

G1.15 ([animation authoring → Checks](../proposals/animation-authoring.md#checks)), `AnimationChecks.Run` in
`MainframeEngine/Src/Animation/Authoring/AnimationChecks.cs`. Claude cannot see the editor, so a clip is measured on its
rig at 60 Hz and at every key time, and each problem comes back as an `AnimationCheckFinding`: the check, its severity,
the time range (consecutive failing samples merge), the subject, the worst value, a message and a suggested fix.
`AnimationCheckReport.HasErrors` is what fails `mfe anim check`; warnings never do.

| Check | Measures | Severity |
|---|---|---|
| `ground` | Feet, toes, hands and hips (bone origins) below the rest pose's lowest foot or toe (on uneven ground, `Ground`: that much above the ground under the joint) | error past 1 cm |
| `footSlide` | A foot in contact (within 2 cm of the ground, moving up or down slower than 0.1 m/s) sliding from where the contact began: the lesser of the ankle's and the toes' horizontal slide, so a foot rolling on its heel or ball is not sliding | warning past 2 cm |
| `range` | Every canonical angle against `HumanoidLimits` (hips pitch and roll against `HipsTilt`); abduct or twist on a hinge | error past the limit + 5° |
| `flip` | Adjacent keys of a rotation track in opposite quaternion hemispheres | error |
| `spike` | A mapped bone's angular speed between samples | error past 1 500°/s |
| `loop` | `Linear`: the pose and the per-frame motion at both ends; `PingPong`: no motion at either end | error past 2° / 1 cm |
| `start`, `end` | The first and last pose's joint angles against the declared named pose | warning past 2° |
| `root` | `InPlace`: hips drift in x/z. `Motion`: hips moving faster than 30 m/s (a jump, error), yaw faster than 180°/s (warning) | warning past 1 cm |
| `physics` | `Motion` only: each flight (both feet off the ground; ankle, toes and heel) whose hips apex is more than 25 % off `g·T²/8` | warning |

- Scripts are not kept, so what a script declared comes in as `AnimationCheckOptions`: the root mode, the start and end
  poses, gravity (`ForScript(script, gravity)` fills them from a pose script). Checks without them are skipped and
  listed in `Skipped`. Contacts are measured, not read from pins.
- `AnimationCheckTolerances` holds every threshold; `With("footSlide=0.03, range=10")` sets them by name (`ground`,
  `footSlide`, `contactHeight`, `range`, `angularSpeed`, `loopAngle`, `loopDistance`, `startEnd`, `rootDrift`,
  `rootYawRate`, `physics`), as `mfe anim check --tolerance` will.
- `ToText()` prints a summary line, the findings (errors first) and the skipped checks.
- An in-place walk cycle slides its planted foot by design (the body is what moves): expect `footSlide` warnings there.

## The `mfe` CLI

The **`animate` skill** (`.claude/skills/animate/SKILL.md`, G1.19; game projects get the same file from the `mfgame`
template) teaches Claude Code the loop below: rig once, write a pose script in its scratch space, bake, read the checks,
render and look at the contact sheet, fix (at most five rounds), and change existing clips with `describe` and edit
scripts, never `--replace` unasked. It also says where `mfe` is in the engine repository, in a game built against a
checkout (`MainframeEnginePath`) and in a package game (an engine checkout with `--project`: the package does not carry
`mfe` yet), and holds a reference of the script fields, the checks and motion notes, with a jump that passes every
check.

G1.16 ([animation authoring → The `mfe` CLI](../proposals/animation-authoring.md#the-mfe-cli)): `Tools/MainframeEngine.Cli/`
builds `mfe`, the engine/editor command-line tool; `anim` is its first command group. In this repo `just mfe …` runs it in
the current directory; a game project runs `dotnet run --project <engine checkout>/Tools/MainframeEngine.Cli -c Release
-- …`. `MfeCli.Run(args, output, error)` is the whole program (tests run it in-process).

| Command | Does |
|---|---|
| `mfe anim rig <model> [--write-meta]` | The bone tree, the humanoid map (each bone's source and confidence), missing and unmapped bones, the rest pose (T/A) and proportions. `--write-meta` stores the map in the `.mfmeta` `humanoid` (`HumanoidMap.Store`). |
| `mfe anim poses` | The named poses, the angle conventions, every canonical bone (required, hinge) with its limits. |
| `mfe anim bake <script.json> [--replace] [--no-link] [--tolerance …]` | A pose script bakes (`PoseBaker`, `PoseLibrary.Write`, linking the library on the first bake); an edit script (`base` + `edits`) edits (`PoseEditor`, `WriteEdit`). Prints the tracks and key counts, the notes, the checks and how to play the clip. |
| `mfe anim describe <library> <clip> --model <m> [--times 0.2,0.4]` | `ClipDescriber` in text. |
| `mfe anim check <library> <clip> --model <m> [--root inPlace\|motion] [--start <pose>] [--end <pose>] [--tolerance …]` | `AnimationChecks`. |
| `mfe anim list <library>` | Each clip's length, loop, tracks, keys and whether it is an untouched bake. |
| `mfe anim render <library> <clip> --model <m> -o <png> [--frames n] [--views …] [--size px] [--frame t] [--flat]` | A contact sheet ([below](#contact-sheets-g1c)). Takes `check`'s `--root`, `--start`, `--end` and `--tolerance` for its report. |
| `mfe anim motiondb build <library>[:clip,…]\|<file.bvh>\|<folder>… --model <model> -o <db.mfres> [--styles a,b] [--tag style] [--mirror] [--credit text]`, `mfe anim motiondb describe <db.mfres>` | Builds a `MotionDatabase` (G1g.4) from checked clips and retargeted BVH takes (errors cut out); describes one: frames, clips (with each one's step asymmetry), tags, size, weights, credit. |
| `mfe anim bvh <file.bvh> --model <model> -o <library> [--from s] [--seconds s] [--name clip] [--replace] [--no-link]` | Retargets a BVH take (100STYLE's XSens skeleton, or bones mapped by name) onto the model into a root-motion library clip, then runs the checks ([BVH import](#bvh-import-and-retargeting-g1g4d)). |
| `mfe anim gait <model> -o <library> [--style walk\|run\|sneak\|limp\|<style.mfres>] [--speed m/s] [--seconds 4] [--terrain flat\|slope\|steps] [--name clip] [--replace] [--no-link]` | Walks the model, an entity with a `Walker` on a `Character3D`, in headless physics, straight ahead after a second's warm-up (`slope`: a 10° incline from 2 m; `steps`: twelve 17 cm by 28 cm stairs up from 2 m), records `--seconds` at 60 Hz into a root-motion clip and runs the checks against that ground ([below](#procedural-locomotion-g1g)). The model's `.mfmeta` humanoid map is used. |

- **Project:** `--project <dir>`, else the nearest `project.mfproj` above the working directory. A run points
  `ContentPaths.ProjectDirectory` and `AssetDatabase.Current` at it and restores both. Models and libraries are project
  paths (`Assets/…`); the script is a file path (it lives in the agent's scratch space, never in the project). Arcs and
  the physics check use the length of the project's `physics3D.gravity`.
- **Output:** text by default; `--json` prints one JSON document with the same data.
- **Exit codes:** 0 ok; 1 the checks found errors (a bake still writes its clip, so it can be edited) or a command
  failed; 2 usage or input errors: a script error (each with its JSON path), a missing file or clip, a refused
  replace. Nothing is written on 2.
- Unknown options are errors; `--tolerance` takes `name=value` pairs (repeatable, comma-separated).

## Contact sheets (G1c)

G1.17 ([animation authoring → Contact sheet rendering](../proposals/animation-authoring.md#contact-sheet-rendering)):
`mfe anim render` writes one picture of a clip to look at, in `Tools/MainframeEngine.Cli/ContactSheet/`.

![A contact sheet of the G1.13 test jump (root motion): six key times from three views, the trajectory strip and the check report, which lists the script's real problems](../images/animation-contact-sheet.png)

- **Layout** (`ContactSheetLayout`): a header (clip, model, length, loop, baked state, library, check summary), one row
  per view (`front`, `side`, `threequarter`) and one column per frame, then the trajectory strip and the check report.
  Frames are the times every track is keyed (refinement-only times left out, evenly thinned to 12), or `--frames n`
  times spaced over the clip (a sampled frame's label ends in `·`), or `--frame t`: one large frame with the views side
  by side. `--size` is the sheet's width (default 1 600 px).
- **Cells** (`ContactSheetRenderer`, an `Engine` with a hidden window): the model on a lit ground (sun shadows, a
  procedural sky), posed with `ClipSampler` and seen from each view in turn, captured with `CaptureFrame` a few frames
  later; each cell renders at twice its size (at most 1 024 px high) and is box-filtered down. The engine has no
  orthographic camera, so a 12° camera far enough away to fit 1.45× the character's height stands in; it looks along
  the character's −forward (front), from its left (side) or from front-left and 12° above (three-quarter), centred on
  the hips' ground position at that time, so root motion stays in frame. `--flat` gives every mesh one unshaded grey:
  silhouettes.
- **Strip** (`ContactSheetComposer`): hips, feet and hands heights above the ground over time at 60 Hz, the frame
  times, and each foot's contact band (from `ClipDescriber`).
- **Text** is drawn on the CPU (`SheetCanvas`, `Font.RenderLine`: Lato for labels, Roboto Mono for the report, the
  report's errors in red and warnings in amber); the sheet is written with `Png.WriteRgba8`.
- The engine's own log goes to stderr (warnings and errors only) while it renders, so `--json` stays one document.
- **Needs a GPU and a display** (macOS: awake). Without one, `render` exits 1 naming the cause; `describe` and `check`
  still give the numbers.

## Guide

[Getting started → Animate a character](../getting-started.md#animate-a-character) walks through exporting from
Blender, importing, playing clips with crossfades, events and a hand attachment.

## Testing

- **Unit** ([`Tests/MainframeEngine.Tests/Animation/`](../../Tests/MainframeEngine.Tests/Animation/)):
  `SkinnedImportTests` (the generated character: skeleton, skin, weights, ten clips, loop modes and events from extras
  and `.mfmeta`, the CPU skinning reference at rest and posed, posed bounds containing every vertex, the import scale,
  clip settings round trip, `CleanClipName`), `AnimationPlayerTests` (loops and events across loops, crossfade values,
  fitting to a duration, queue, seek/stop/pause, backwards and ping-pong events, process modes and autoplay,
  `BoneAttachment3D` keeping a mesh and a light on the bone, global poses, scene round trip, static surfaces),
  `AnimationHeadlessTests` (events on the same frames every run under `HeadlessHost`, a root-motion body ending at the
  same pose every run, 0 B steady playback with crossfades, events and palettes), `RootMotionTests` (the pose without the
  motion, per-update replacement, vertical, loop wraps over one and several loops, backwards, turns carried into the
  facing closing a circle in small or large steps, a 360° clip, crossfade weights, settings changes, the yaw
  extraction), `RootMotionCharacterTests` (the character's jump and circle moving a turned `CharacterBody3D`; 0 B with
  crossfades, `MoveAndSlide` and palettes for four walkers), `ValueTrackTests` (value kinds and sub-components, discrete
  values, cubic and transitions, loop wrap, bezier, method keys across loops, backwards and ping-pong, deferred and
  immediate, audio keys, blend times, sync state, value crossfades, `.mfres` round trip, 0 B over 1 000 nodes). `SkeletonPoseTests` (40 characters with crossfades,
  interrupted ones and stops for 40 frames: poses worked out together on 0, 3 and 7 workers equal those read one by one; a waiting pose is
  not lost to another clip; 0 B). Generator:
  `AnimationMethodsGetInvokersAndInvalidOnesAreReported` (MFG011). Benchmark: `AnimationBenchmarks`.
- **Runtime IK** (`TwoBoneIk3DTests`): a node chain reaching its target with the knee towards the pole and the bones'
  lengths kept, a target out of reach, a partial influence that does not feed on itself and a re-posed hip, influence 0
  and the target's rotation, skeleton bones, 40 characters' chains solved together the same as one by one, a clip under an IK, bones
  assigned anew, and 0 B a frame.
- **Rigs of nodes** (`NodeRigTests`, `HumanoidRigAllocationTests`, G1g.1): the `NodeRobot` test asset (MOTH's
  robot shape, built in code) measured, posed and read back within 0.5°, a knee flex bending its node backwards, the rest
  pose restoring every joint, unmapped joints left to the game, missing joints named, detection of its hips and legs, and
  0 B `ApplyPose`/`ReadPose(into)` on a skeleton and on nodes.
- **Authoring** (`Tests/MainframeEngine.Tests/Animation/Authoring/`, G1c): `PoseScriptParserTests`, `TwoBoneIkTests`,
  `PoseBakerTests`, `PoseLibraryTests` (G1.13), `ClipDescriberTests` (the baked jump's angles, contacts, eases and partial
  keys read back; a hand-made clip; the text), `PoseEditScriptParserTests` (every edit error names its path) and
  `PoseEditorTests` (only named keys change, inserts, new tracks, hand-placed keys kept, eases, arcs ×1.3 and absolute,
  pinned feet holding when the hips go lower, IK targets, the `BakedHash` rules, apply errors) and `AnimationChecksTests`
  (a clean squat passes; the G1.13 test jump's real problems are found; a clip built to break each check reports it;
  tolerances move the thresholds) on the test character; `MfeCliTests` runs `mfe anim` in-process on a temp project (help
  and usage errors, rig and `--write-meta`, poses, bake with links and checks, exit 1 on check errors and 2 on script
  errors, the replace guard, an edit script, describe and check with options, JSON output, restored globals, render's
  option errors) and `ContactSheetLayoutTests` (frames, geometry, the canvas, a composed sheet). Render:
  `ContactSheetTests` runs `mfe.dll` out of process on a temp project (every cell of a shaded and a `--flat` sheet
  shows the character; `--frame` with `--json`).
- **Editor:** `EditorReloadTests` (G1.18: a linked library rewritten on disk reloads into the open scene's player, the
  editor's own save is no reload, unsaved edits ask first, a model that now links a library reopens the clean scene and
  asks for a dirty one, an instanced model's player previews read-only), `AnimationNodesTests` (warnings, icons), `AnimationEditorTests` (every undo action, key buttons and K,
  drags with snap and cancel, rubber band, method and audio keys, preview capture and restore, saving while previewing),
  `TimelineTests` (zoom around the mouse, ruler steps); the song tab's tests run on the shared timeline.
- **QA:** [`Tests/QA/animation-walkthrough.qa`](https://github.com/Mainframe-Games/mainframe-editor/blob/main/Tests/QA/animation-walkthrough.qa) (editor
  repo): create an animation on a player, key a node's position from the inspector at two
  times, scrub, capture the panel.
- **Test asset:** `Tests/Assets/Models/Character/character.glb`, written by
  [`SkinnedCharacter`](../../Tests/MainframeEngine.Tests/TestAssets/SkinnedCharacter.cs) (31 bones, two primitives,
  ~6 000 triangles, ten actions (`jump` and `circle` carry root motion in the hips), both event forms, a `.mfmeta` clip); `TheCommittedCharacterMatchesTheGenerator` keeps it
  in sync (`UPDATE_TEST_ASSETS=1`).
- **Render** (`SkinnedTests`): `skinned` (two posed characters with CSM and point shadows, an outline overlay and a
  hand-attached hammer and torch; self-checks the dispatch count, a pick on the raised hand and the torch position;
  golden), `skinned-crowd` (12 characters crossfading: 0 B with the prepass and TAA, and the 120 fps budget).
- **Demo:** the `animation_3d` scene ([Demo](../tools/demo.md)) plays the same clips on [entities](entities.md).

## Known issues

- No blend trees, IK beyond the two-bone `TwoBoneIk3D` or morph targets ([Animation graph](../proposals/animation-graph.md),
  [Animation authoring](../proposals/animation-authoring.md)).
- The panel has no curve view for bezier tracks (their handles are edited as data), no copy/paste or duplicate of keys,
  no play-backwards button and no track filter; tracks are added from the inspector's key buttons, K and the method and
  audio buttons, not a `+` menu. Imported libraries are edited with the scene; there is no "Save animations as `.mfres`"
  yet ([Editor viewport tools](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/editor.md#viewport-tools), G7).
- Normals are skinned with the palette's 3×3 (renormalised), not its inverse transpose: non-uniform bone scale shades
  slightly wrong.
- Skinned instances draw one by one (no instancing of identical characters).
- The editor's viewport focus and selection box use the mesh's bind-pose bounds.
- Skinned surfaces with vertex colours draw their prepass without skinned motion vectors (the `MeshDepthExt` path).
- Root motion comes from bone tracks only (not a plain `Node3D`'s), has no accumulators (Godot's
  `get_root_motion_position_accumulator`), and a hips-as-root rig hands the hips' sideways sway to the body. The G1c
  baker's `root: "motion"` is not written yet.

## Changes from the proposal

G1a followed the Keyframe animation proposal (now folded into this page) with these differences:

- **Timeline extraction:** one `Src/Timeline/` with `TimelineZoom` (not `TimelineViewState`, which the video timeline
  already names), `TimelineRuler`, `TimelineSnap`, `TimelineHost` and `TimelineCanvasBase`. The song tab's gestures stay
  its own; the press/drag state machine (`TimelineGestures`) was not extracted, because the song and animation gestures
  share little beyond the threshold.
- **Undo** is two snapshot actions (`AnimationEditAction` over an animation's tracks and settings,
  `AnimationLibraryAction` over a library's list) instead of seven fine-grained ones: an animation's key arrays are small,
  and one shape covers every edit.
- **Track list** is part of the panel's chrome, not a separate data-bound list; the `+` add-track menu became the
  inspector key buttons, K, and two header buttons for method and audio tracks.
- **Not built:** the curve view, Alt-duplicate, key copy/paste and Cmd/Ctrl+D, play backwards, the track filter and the
  missing-target warning icon, persisting the tab and pin in `editor_layout.json`. They are follow-ups (see Known issues).
- **Events** stay an `EventTrack` beside method tracks (games already subscribe to `AnimationEvent`).
- **Engine methods:** the audio players' `Play`/`Stop` and the particles' `Restart` are `[AnimationMethod]`s, so method
  tracks work on built-in nodes too.

Still open from the proposal: compute versus vertex-shader skinning on mobile; Assimp versus a glTF reader; large clips
as JSON once G7 saves them; editing external `.mfres` libraries with their own history; built-in replication of player
state (games use `GetSyncState`); an auto-key (record) mode; discrete string and resource tracks; morph targets and
instancing identical skinned characters.

## Related

[Animation authoring](../proposals/animation-authoring.md) · [Asset pipeline](../assets/asset-pipeline.md) ·
[Materials & meshes](../rendering/materials-and-meshes.md) · [GPU resources](../rendering/gpu-resources.md) ·
[Post-processing](../rendering/post-processing.md) · [Shadow system](../rendering/shadow-system.md) · [Scene graph & nodes](../engine/scene-graph-and-nodes.md)

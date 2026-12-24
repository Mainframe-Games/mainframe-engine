# Spine Integration

> The engine-owned replacement for new work is planned in [2D skeletal animation](../proposals/skeleton-2d.md) (G17,
> [ADR 0184](../../memory/decisions/0184-engine-owned-2d-skeletal-animation.md)). Spine stays for teams with Spine
> licences; its rigs import into the new format with the Spine JSON importer.

## Purpose

Spine skeletons as entities, animated on all cores: in the 3D world, lit and with a shadow, or on the [2D canvas](#on-the-2d-canvas). An entity with a `SpineFigure` and a place shows one.
([ADR 0370](../../memory/decisions/0370-spine-figures-of-entities.md), [ADR 0398](../../memory/decisions/0398-the-smaller-nodes-as-entities.md)) The runtime is spine-csharp **4.3** (fork branch `4.3`, ADR 0116), for binary `.skel` and `.json` exports.

```csharp
var guard = ResourceHandle.Of(new SpineModel { Folder = "Assets/Models/Spine/Guard", Scale = 0.005f, Billboard = BillboardMode.FixedY });
world.Spawn(place, new SpineFigure(guard, "idle") { Blend = 0.2f });

[System]
private static void Move(ref SpineFigure figure, in BodyVelocity3D velocity)
{
    figure.Clip = velocity.Linear.LengthSquared() > 0.1f ? s_walk : s_idle; // another name starts that clip; the same one goes on
    figure.Flipped = velocity.Linear.X < 0f;
}

private static readonly StringName s_walk = "walk", s_idle = "idle";
```

`SpineModel` is what figures share: the folder of the export, how large it is, whether it faces the camera, its shadow. Change it, and every figure with it changes. The skeleton data and the atlas pages are in memory once for each folder,
until ten seconds or so after its last figure is gone.

## What it plays

`SpineFigure` works as an [`Animator`](../animation/entities.md#clips) does:

| | |
|---|---|
| `Clip`, `Blend` | What plays. Writing another name starts it, mixed in over `Blend` seconds |
| `Loops`, `Next` | Whether it starts over; what to go on with, in a loop, when it does not and has ended |
| `Speed`, `Paused` | A negative speed plays backwards, without events |
| `Play`, `Restart`, `Seek` | `Play` sets the above in one call. A clip at its end starts again with `Play` or `Restart` |
| `Position`, `Finished` | Where it is |
| `Skin`, `Color`, `Flipped`, `Visible` | How it looks. A hidden one plays on |

A `ClipEvent` comes for each event of the clip, such as a `footstep`, and a `ClipFinished` when one that does not loop has ended.

## More of Spine

The world resource `SpineFigures` has the skeleton and the animation state of an entity, for all that the component does not say:

```csharp
[System(Schedule.PostUpdate)]
private static void Aim(Entity entity, in Gunner gunner, Res<SpineFigures> figures)
{
    if (figures.Value.SkeletonOf(entity) is not { } skeleton)
        return; // spawned since the last frame
    skeleton.FindBone("gun").Pose.Rotation = gunner.Angle; // after the clips, before the vertices
}
```

`StateOf(entity)` plays clips on more tracks (`SetAnimation(1, "aim", true)`) and has the mix times. Track 0 belongs to the component. The listeners of a state are called on a job worker.

## On the 2D canvas

With a `LocalTransform2D` instead, the figure is on the canvas, among the [sprites](sprites-of-entities.md#what-is-in-front) and with their `DrawOrder` and `CanvasLook`. `Scale` is in pixels per unit of the skeleton:

```csharp
var hero = ResourceHandle.Of(new SpineModel { Folder = "Assets/Models/Spine/Hero", Scale = 0.5f });
world.Spawn(new LocalTransform2D(new Vector2(640, 500)), new SpineFigure(hero, "idle"));
```

A `SpineModel` can have a `SpineSkeletonDataResource` as its `Data` instead of a folder, with the atlas, the skeleton and the mix times that it names. `SpineFigures.PlaceOnCanvas(entity, "hand")` says where a bone is, for what is held in it.

## Key types

| Type | File | Role |
|---|---|---|
| `SpineFigure` | [Animation/Entities/SpineFigure.cs](../../MainframeEngine/Src/Animation/Entities/SpineFigure.cs) | The component: what plays and how it looks |
| `SpineFigures` | [Animation/Entities/SpineFigures.cs](../../MainframeEngine/Src/Animation/Entities/SpineFigures.cs) | The world resource: skeletons, animation states, vertices on the workers, drawing |
| `SpineModel` | [Rendering/Spine/SpineModel.cs](../../MainframeEngine/Src/Rendering/Spine/SpineModel.cs) | The export and how it stands, shared by figures |
| `SpineSkeletonDataResource` | [Rendering/Spine/SpineSkeletonDataResource.cs](../../MainframeEngine/Src/Rendering/Spine/SpineSkeletonDataResource.cs) | An export by its files, with the mix times between its animations |
| `SpineFolder` | [Rendering/Spine/SpineFolder.cs](../../MainframeEngine/Src/Rendering/Spine/SpineFolder.cs) | A folder's `.atlas` and its `.skel`, else its `.json` (throws if missing) |
| `SpineRenderer` (internal) | [Rendering/Spine/SpineRenderer.cs](../../MainframeEngine/Src/Rendering/Spine/SpineRenderer.cs) | Builds the vertices of one skeleton, owns their buffers |
| `SpineAtlasTextures` (internal) | [Rendering/Spine/SpineAtlasTextures.cs](../../MainframeEngine/Src/Rendering/Spine/SpineAtlasTextures.cs) | The atlas pages, their descriptor sets and the pipeline, shared by the figures of an export |
| `SpineCanvas` (internal) | [Rendering/Spine/SpineCanvas.cs](../../MainframeEngine/Src/Rendering/Spine/SpineCanvas.cs) | The triangles on the 2D canvas |
| `SpineGeometry` | [Rendering/Spine/SpineGeometry.cs](../../MainframeEngine/Src/Rendering/Spine/SpineGeometry.cs) | Walks a skeleton's draw order for both: sequences, tints, clipping |
| `SpineTextureLoader` | [Rendering/Spine/SpineTextureLoader.cs](../../MainframeEngine/Src/Rendering/Spine/SpineTextureLoader.cs) | Decodes atlas pages to RGBA (StbImageSharp); `page.rendererObject = page index` |
| Spine runtime | `Plugins/Spine/spine-csharp` | Vendored git submodule. Do not modify. |

## Per-frame data flow

```mermaid
flowchart TD
    subgraph Update["Before PostUpdate, on the workers"]
        U1["AnimationState.Update(dt)"] --> U2["AnimationState.Apply(Skeleton)"]
        U2 --> U3["Skeleton.Update(dt) (physics time)"]
    end
    subgraph Build["Once transforms are final, on the workers"]
        U3 --> B1["Skeleton.UpdateWorldTransform(Physics)"]
        B1 --> B2["SpineRenderer.BuildVertices(ZSpacing, Scale × GlobalTransform, ShadowAlphaThreshold)"]
        B2 --> V[("CPU: Vertex[ ] (stride 40)<br/>+ batches by atlas page")]
    end
    subgraph Shadow["RenderServer.RenderShadows (per light / face)"]
        V --> S0["PrepareShadowCasting(camera): shadow pose = Billboard.Face(model, Billboard, view)"]
        S0 --> S1["upload vertices → frame-slot VB (once per BuildVertices, shared with the colour pass)"]
        S1 --> S2["SpineCasterPipeline (alpha-tested, no culling)<br/>push model (64/80 B), atlas page at set 1 per batch, draw"]
    end
    subgraph Main["RenderServer.RenderMain"]
        V --> M1["Frame.EnsureCamera/EnsureLights (set 0, once per frame), upload vertices (if not yet)"]
        M1 --> M2["bind sets 0,1 (+ texture set 2 per batch)<br/>push this view's billboarded model + worldNormal, CmdDraw per batch"]
    end
```

Each skeleton is independent of the others. A system in `Schedule.PostUpdate` that turns bones runs between the two steps. A view draws the figures in its frustum, the far ones first, as their edges blend.

### Vertex building

- Walks `Skeleton.DrawOrder`. A `RegionAttachment` produces 6 vertices (two triangles, not indexed).
  A `MeshAttachment` produces one vertex per triangle index.
- Each slot is pushed `ZSpacing` (default 0.01) further along z to avoid z-fighting.
- Tint = skeleton RGBA × slot RGBA, straight (never × alpha) and sRGB-authored; premultiplication happens
  once, in the fragment shader.
- A new batch starts whenever the atlas page changes.
- The CPU arrays start at 1024 vertices and **grow** (doubling) when a pose needs more; GPU vertex
  buffers grow the same way per frame slot. Steady-state poses never allocate.
- The order is the one that Spine documents, so the drawn pose is this frame's.
- `Scale` scales x and y of the model matrix, not the skeleton, which only has the signs of a flip: `ZSpacing` stays in
  metres and bones are in skeleton units. Spine's IK solver uses absolute epsilons (e.g. a parent determinant ≤ 0.0001), and
  a skeleton scaled below ~0.01 solved a crumpled pose; the `spine-small-scale` render test guards this.

| CPU vertex (40 B) | Offset |
|---|---|
| `vec3 Position` | 0 |
| `vec2 Uv` | 12 |
| `vec4 Color` | 20 |
| `float ShadowAlphaThreshold` (the casters read `Color.a` and it as one `vec2` at 32) | 36 |

### Descriptor sets

| Set | With `ShadowSystem` | Without `ShadowSystem` |
|---|---|---|
| 0 | the per-frame shared set (`FrameContext`): camera + lights UBO | same |
| 1 | `ShadowSystem.MainDescSetLayout` | renderer's "no shadows" fallback (same layout, everything lit) |
| 2 | `sampler2D uTexture`, one static set per atlas page | same |

Push constant (128-byte vertex+fragment range, 80 B used): `mat4 model` + `vec4 worldNormal`. The normal is
`normalize(TransformNormal(+Z, model))`, so the whole skeleton shares one normal.

Pipeline: `SpineLit.vk.{vert,frag}`, no culling, CCW, **premultiplied** blend (`One/OneMinusSrcAlpha`),
depth test and write `Less`. The fragment shader discards alpha < 0.01. Pages are `GpuTexture`s with a
Linear/ClampToEdge sampler: straight-alpha atlases `R8G8B8A8_SRGB`, premultiplied (`pma: true`, e.g.
SpineBoy) `R8G8B8A8_UNORM`, which the shader un-premultiplies, decodes and re-premultiplies
(specialization constant `kPremultipliedTexture`) — see [Color pipeline](../rendering/color-pipeline.md#spine-premultiplied-alpha).
Vertex buffers are per-frame-slot `GpuBuffer`s that grow by doubling, written once per frame slot after each
`BuildVertices` and drawn by the colour pass and the shadow casters alike; `Dispose` defers to the deletion queue.

## Shadows

ADR 0204. Spine casts into every shadow pass: cascades, spot atlas tiles and point cubes. It is not batched and has
no bounds, so it is never culled per pass. The casters are `ShadowSystem.SpineCasterPipeline(point)`, built once by
`EnsureSpineCasters` when the first atlas is on the GPU:

- `Spine/SpineShadow2D.vk.vert` + `SpineShadow.vk.frag` for cascades and spot tiles.
- `Spine/SpineShadowPoint.vk.{vert,frag}` for cubes (linear distance, like the other point casters).
- No culling: a flat skeleton casts whichever side faces the light.

Their layout (`SpineCasterLayout`) is the plain caster layout plus set 1:

| Set | Contents |
|---|---|
| 0 | the light view-projection ring (dynamic offset), bound by `ShadowSystem.RecordPass`; compatible because the push ranges match the plain layouts (64 B vertex; 80 B vertex+fragment for points) |
| 1 | the atlas page: the same descriptor set as the colour pass's set 2, from the identically defined `SpineAtlasTextures.CreateTextureSetLayout` |

The fragment discards where `atlas alpha × tint alpha < SpineModel.ShadowAlphaThreshold`. The threshold is in
the range 0–1, with a default of 0.5. It travels in each vertex: the 2D push range is full with the model matrix.

- Attachments cast their silhouettes, not their quads.
- A slot or skeleton fading out (tint alpha) fades its shadow.
- 0 discards nothing: the quad shadows from before ADR 0204.
- A premultiplied page's alpha is the same as a straight one's, so both atlas kinds test alike.

## Billboards

`SpineModel.Billboard` (`BillboardMode`, as of sprites and labels) is done on the CPU (ADR 0199/0204):

- **`FixedY`** turns the skeleton about world Y to face the camera and keeps it upright.
- **`Enabled`** also tilts it back to meet the view.

The figure's position and scale are kept and its rotation is ignored.

- **Colour pass:** each view pushes `Billboard.Face(model, mode, camera.ViewMatrix)`, and the lighting normal comes
  from that matrix. Each view sees its own facing skeleton.
- **Shadows:** before each shadow render, `RenderServer` calls `SpineFigures.PrepareShadowCasting(camera)` with the camera
  the shadows are rendered for. The skeleton then casts from the pose that view sees.
- **Flips:** `Flipped` (the skeleton's `ScaleX` sign) and a negative `Scale` live in the vertices, so they still
  mirror a billboarded skeleton. `ZSpacing` stays along the billboard's +Z, toward the camera.

## Invariants

- Without a `ShadowSystem` (`RenderServer.ShadowsEnabled = false`) the pipeline binds the renderer's fallback at set 1 and nothing
  casts a shadow.
- Atlas pixel arrays are released after the GPU upload (`SpineTextureLoader.ReleasePixelData`); only the
  page sizes stay.
- Spine is drawn after opaque geometry. It alpha-blends but also writes depth.

## Tests

`SpineFigureTests.cs`: poses against Spine's own order, scale, place and mirroring, clips, mixes, tracks, skins, events, pausing, bones turned by a system, shared exports, shadow thresholds, 0 B a frame for 60 figures on the workers, a converted scene, and
where a figure is on the canvas. `SpineFolderTests.cs`: which files a folder loads. Render tests: `SpineShadowTests`, `SceneTests` with `spine`, `spine-small-scale` and `spine-2d`, and `canvas-parts`.

## Known issues

- Per-slot blend modes and two-color tint are ignored, on the canvas too (clipping attachments are applied by `SpineGeometry`). Per-command
  canvas blend modes, planned in [2D skeletal animation](../proposals/skeleton-2d.md#canvas), would let the canvas honour slot blend modes.
- Only `atlas.Pages[0].pma` is honoured.
- Shadows are alpha-tested per pixel against the atlas (ADR 0204). Two limits remain:
  - Each figure is a draw per atlas page and casts into every shadow map; it is never culled per pass.
  - With several views in a frame, the shadows come from one billboarded pose: the view's that renders them.
- An export is loaded when its first figure appears, on the main thread. Spawn a hidden one early to have it ready.
- A figure goes on once a frame, not with the physics. Use `Paused` and `Seek` to do it by hand.

## Related docs

[Scene graph & nodes](../engine/scene-graph-and-nodes.md) · [Lighting](../rendering/lighting.md) · [Shadow system](../rendering/shadow-system.md) ·
[Color pipeline](../rendering/color-pipeline.md)

# GPU scene

## Purpose

With `RenderServer.GpuCulling` the GPU culls the static meshes of the main view and of its shadow passes, and picks their levels of detail. The CPU then only
finds the [chunks](render-world.md#areas) in view, so its part of a frame no longer grows with the number of instances
(issue [#442](https://github.com/Mainframe-Games/mainframe-engine/issues/442), phase S4 of the
[engine scaling](../proposals/engine-scaling.md) proposal, [ADR 0410](../../memory/decisions/0410-the-gpu-culls-the-main-view.md)).

```csharp
Tree.Servers.Render!.GpuCulling = true;   // off by default; from the next frame on
```

It draws the same picture as the [CPU's culling](render-world.md#culling), and nothing else changes for a game.

## How it works

```mermaid
flowchart LR
    W["Render world:<br/>changed rows"] -->|SceneRows| T["Tables:<br/>bounds, models"]
    W --> C["CPU: chunks in view,<br/>a bucket per set and level"]
    C --> K1["SceneCull:<br/>test, count"]
    T --> K1
    K1 --> K2["SceneArgs: places,<br/>indirect draws"]
    K2 --> K3["SceneInstances:<br/>write"]
    K3 --> D["Indirect draws"]
```

- **`GpuScene` keeps every row of the [render world](render-world.md) in three tables on the GPU**: what culling reads of every instance (32 bytes), what it
  reads of those with a visibility range or in view (16 bytes), and what drawing needs besides (64 bytes). A chunk of the world has a run of places for as long as it exists.
- **Only rows that changed are written again.** Each row of the render world has a revision, and `GpuScene` remembers whose row, of which revision, every place holds. The changed ones go
  into one buffer, and a compute pass (`SceneRows`) puts them in their places. One pedestrian among a thousand walls costs one row; a world that stands still uploads nothing. Tables have a quarter more room than a world needs when it is loaded. When nine tenths are used, larger ones are made on a worker, and what is in the old ones is copied over on the GPU when they are full.
- **A bucket holds the instances of a set at one level of detail.** There is one for every level of every set in the chunks in view, because the CPU does not
  know which ones the GPU will pick. Empty ones draw no instances.
- **Draws share buckets.** Writing the instances is most of the work, so an instance is written once for all draws of its set that pick the same level: a next
  pass, or a surface with the same levels. Each draw still has its own indirect draw and its own entry in the draw list.
- **Three compute passes run before anything is drawn.** `SceneCull` tests range and frustum and counts each instance into its buckets.
  `SceneArgs` gives every bucket its places and writes its indirect draws. `SceneInstances` writes the instances there, relative to the
  [render origin](render-origin.md), with their decals and, for the depth prepass, last frame's matrices.
- **Shadow passes are views too**: every cascade, spot light and cube face of the frame has its own frustum, light range and buckets, and one more set of
  the three compute passes culls them all. They follow the rules for [caster levels](shadow-system.md) and pick the main view's levels of detail, as on the CPU.
- **The profiler** shows the passes as `Culling` among the GPU zones, once for the view and once inside `Shadows`, and the changed rows before them as `Scene upload`.

## When to turn it on

It moves work from the CPU to the GPU, so it helps a game that waits for its CPU. Measured on an M5 at 2560x1440, with shadows, for a camera among the instances
that has up to a third of them in view (`gpu-scene`), in ms per frame:

| Instances | CPU work, off | CPU work, on | GPU time of culling the view |
|---|---|---|---|
| 10,000 | 2.15 | 1.55 | 0.26 |
| 100,000 | 2.82 | 2.34 | 0.30 |
| 1,000,000 | 4.74 | 2.51 | 0.66 |

The GPU time grows with the instances drawn: a million that are all in view take 2.0 ms. Most of that is writing the instances, not testing them.

## Occlusion

With `RenderServer.OcclusionCulling` on top (issue [#444](https://github.com/Mainframe-Games/mainframe-engine/issues/444),
[ADR 0409](../../memory/decisions/0409-occlusion-is-tested-against-last-frame.md)), the main view also leaves out what is behind something else: a street does not draw the city behind its houses.

```csharp
Tree.Servers.Render!.GpuCulling = true;
Tree.Servers.Render!.OcclusionCulling = true;   // off by default; turns the depth prepass on
```

- **After the depth prepass, `DepthPyramid` keeps the farthest depth of every 4x4 pixels**, and of ever larger squares up to 512 pixels, in a buffer. Two dispatches make its eight levels.
- **The next frame's `SceneCull` projects the bounds of each instance as last frame's camera saw them** and compares their nearest corner with at most 3x3 texels of the level that fits. An instance
  is hidden when all of them are nearer to the camera. The camera may turn as it likes in between: what it did not see last frame counts as visible.
- **Whatever it cannot tell counts as visible**: an instance that was partly outside the view, touches the near plane or covers more than three of the largest texels, and everything in the first frame, after `ResetTemporalHistory`, with another camera, or when the camera moved more than 2 m since the last frame.
- **What moves is tested with a box that also holds where it was last frame.** Otherwise the depth it drew there itself could hide it when it moves away from the camera.
- **What comes out from behind something is one frame late** if it was wholly hidden: the camera has moved since the depth was drawn, or what was in front of it has. The same happens when a mesh is swapped for a much smaller one.
- Only the instances the GPU culls are left out, but everything in the depth prepass hides them, skinned meshes and terrain too. Shadow passes are not tested: what is hidden may still cast into the view.
- Textures of hidden instances are still requested, so they are there when it comes out.

It costs the pyramid (`Depth pyramid` in the profiler), a test per instance, and the depth prepass if nothing else needs that. So it pays where much is hidden that is dear to draw: many triangles, or
draws that shade what is painted over later. It does not in a city of plain boxes: `Examples/Scale` on an M5 at 2560x1440, p50 in ms per frame (2026-12-25):

| | Culling on the CPU | GPU culling | and occlusion |
|---|---|---|---|
| GPU, whole frame | 4.95 | 5.13 | 5.22 |
| Main pass | | 3.95 | 3.19 |
| Depth prepass | | | 0.35 |
| `Culling`, `Scene upload` and `Depth pyramid` | | 0.48 | 1.01 |
| CPU | 3.55 | 4.85 | 4.85 |

GPU culling costs CPU time there because 100,000 pedestrians move, and each is written for the GPU in every frame. The occlusion test uses up what the prepass saves, also for a game that has the prepass anyway (ambient occlusion, temporal anti-aliasing). Measure your own scene: `mfe run --report` has the GPU zones.

## Texture streaming

[Texture requests](texture-streaming.md) need the distance of the nearest visible instance of each set. `SceneCull` keeps the least one per set (`GpuSetDistances`),
with the instance's scale and the camera's lookahead in it, and the CPU reads it back about three frames later. A texture therefore asks for
the same level as with the CPU's culling, a few frames later. Nothing is measured while there are no requests.

## What the CPU still draws

The CPU keeps a list of these rows for each chunk, and goes through no others.

- Instances that fade, face the camera, have a game's own range test or are asked every frame (skinned meshes, sprites, multimeshes).
- Blended materials, which sort by depth. The GPU culls their shadows.
- The shadows of instances whose range has a margin to fade in.
- Sub-viewports and [offscreen views](camera-and-environment-of-entities.md#views-into-a-texture).
- Everything, on a device without `drawIndirectFirstInstance` or with fewer than 12 storage buffers per shader stage, and in a view that may show
  more instances than one buffer holds (1.5 million where buffers end at 128 MB, as on lavapipe), or whose world has more than fit (a million there).

## Limits

- The order of the instances in a bucket differs from frame to frame. Opaque surfaces at exactly the same depth may swap.
- A shadow pass has an indirect draw for every level of every casting set in reach, also those that turn out empty, and does not merge sets that cast alike.
- A shadow pass whose chunks are in reach but whose casters are not is still rendered, without casters.
- `MeshStats.GpuInstances` and `GpuShadowInstances` say how many instances the GPU tested. How many it drew is not read back.

## Tests

`RENDER_GPU_CULLING=1` turns it on in any render test, for comparison:

```bash
RENDER_GPU_CULLING=1 just test-render-filter Lod
```

A few scenes check the CPU's draw lists themselves and fail then. `GpuSceneTests` (render tests) reads back what the GPU draws in a scene of 20,000
entities that change, compares it with the CPU's culling for the view and every shadow pass, compares whole scenes, runs the texture streaming scenes, and checks that frames allocate nothing.
`gpu-scene --count 1000000` runs the comparison with a million, and with `--alloc 60:240 --profile --no-shadows` it prints the GPU time of `Culling`
for a camera among them. `gpu-scene-all` does so for one that sees them all.

`RENDER_OCCLUSION_CULLING=1` besides turns occlusion on. `OcclusionTests` counts what is drawn behind a wall that goes away and comes back, of a ball that runs away and after the camera jumps, and
compares a walk round a street corner and whole scenes with the pictures without occlusion. `NothingPopsInAMovingStreet` compares every one of 120 frames, also of a run at 24 m/s with turns of 30 degrees a frame.

## Key files

| File (`MainframeEngine/`) | What |
|---|---|
| `Src/Rendering/Meshes/GpuScene.cs` | The tables, their places and uploads |
| `Src/Rendering/Meshes/GpuCull.cs` | The buckets, buffers and compute passes of a view, or of a frame's shadow passes |
| `Src/Rendering/Meshes/DepthPyramid.cs`, `Assets/Shaders/Mesh/DepthPyramid.vk.comp.slang` | The farthest depths of the last frame |
| `Src/Rendering/Meshes/GpuSetDistances.cs` | How near each set's instances are, read back for texture requests |
| `Src/Rendering/Meshes/MeshRenderer.GpuScene.cs` | When a view and its shadow passes use it, and their draws |
| `Assets/Shaders/Mesh/Scene*.vk.comp.slang`, `include/gpu_scene.slang` | The kernels |

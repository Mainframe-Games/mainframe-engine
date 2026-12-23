# Render origin

A float steps by 4 mm at 50 km, which a view matrix turns into visible jitter. The GPU therefore gets positions relative to a
**render origin** near the camera ([#440](https://github.com/Mainframe-Games/mainframe-engine/issues/440),
[ADR 0323](../../memory/decisions/0323-world-coordinates.md), design in [World coordinates](../proposals/world-coordinates.md#the-render-origin)).

**It is off** (`RenderServer.FollowsCamera`, internal) until everything listed below subtracts it. Until then the
origin is always zero and nothing changes.

## The rule

- Every `World3D` has one origin per frame, chosen by `RenderServer.PrepareFrame` from the camera of the view that draws it.
- It is zero until the camera is more than 1,024 m away along X or Z, then the multiple of 1,024 m nearest to the camera, and it stays
  there until the camera is more than 1,024 m away again. Moving back over the line does not move it.
- **It has no height.** Fog, clouds and water compare Y with a height of the world. A world is wide rather than tall; a game that
  climbs many kilometres sets `World3D.OriginCell`.
- **The CPU works in the coordinates of the nodes**: culling, picking, light selection and level of detail. Only what is written for a
  shader is relative. `RenderOrigin` has the arithmetic; its `View` makes the translation of a view matrix again from
  `position - origin`, because the matrix of the camera has already lost it.

## Who subtracts it

| Written for the GPU | Where |
| --- | --- |
| Camera, previous view-projection (motion vectors, TAA) | `FrameContext.Origin`, `WriteCamera`, `ViewHistory` |
| Lights and light clusters | `LightEnvironment.WriteUbo`, `LightClusters.Build` |
| Light probes, reflection probes, the terrain macro rectangle | `FrameContext.WriteCamera` |
| Mesh instances, their previous transforms, shadow casters, multimeshes | `MeshInstanceData`, from `InstanceWriter`, `RenderCulling.PlaceCasters`, `MeshRenderer` and `MultiMeshGpu` |
| Shadow maps | `ShadowPlanner.Plan`: plans relative to the origin; the frustum of a `ShadowPass` stays in the coordinates of the nodes |
| Decals, Spine, 3D text, particles | Their model matrix, or the box of the decal, where they fill it in |
| Debug lines and gizmos | Every vertex, while it is copied to the GPU, and only when the origin is not zero |
| The scene grids | A push constant; the analytic grid takes the origin modulo 1,000 cells for its near lines |
| Post effects | `PostCamera`: view, position and previous view-projection |
| Clouds | The drift in `FrameData.CloudField`: `FrameContext.WriteCamera` takes the origin off |
| Patterns fixed to the world | The shaders themselves, see [below](#patterns) |

When the origin moves, the kept shadow maps are all drawn again in that frame, and a multimesh writes its instances again.

The texels of the cascades stay fixed in the world (`ShadowMath.SphereLightMatrix`), so no shadow's edge moves with the origin.

**Still to do:** GPU instance sources (a game's kernel writes world transforms) and the positions a game's own shaders see.

## Patterns

Waves, wind, noise and textures laid over the ground read the position as a coordinate, and would jump when the origin moves. The
origin is in the frame block (`frame.renderOrigin`), and `include/frame.slang` has two ways to put it back:

| Pattern | Write | Precision |
| --- | --- | --- |
| Slow and never repeating: gusts, macro noise, moss | `originToWorld(p)`, `originToWorldXZ(p.xz)` | 4 mm at 50 km |
| Repeating, `k` times per metre: textures, waves, stripes | `p.xz * k + renderOriginUv(k)`, or `renderOriginTurns(k)` for a direction | Exact |

- **Hex tiling** (`include/hex_tiling.slang`) hashes the number of its cell, so it takes the origin both ways.
- **Tree wind** hashes the pivot of each branch, where one changed bit is another phase. It moves the model matrix back into the world
  and transforms the pivot with that, which gives the same bits before and after a move for every tree within about 500 m of the camera.
- **The shadow casters** have no frame block: the origin comes with the light's matrix in set 0.
- **The CPU mirrors** (`OceanWaves`, `CloudField`) work in the coordinates of the nodes, as the shaders do after this.

A shader that takes a direction from two points subtracts them before it adds the camera's position. Volumetric fog and clouds did not,
and their rays were off by a thousandth of a radian a kilometre from the origin.

Comparing whole scenes also found that contact shadows were missing beside the sky, near the origin too: the filtered lookup mixed in
the sky's depth. Leaves had a white fringe against the sky, which is gone.

## What it does not fix

What the CPU computes in the coordinates of the nodes keeps the precision of those: at 50 km a node moves in steps of 4 mm, and so do
particles simulated in world coordinates, on the CPU and the GPU. Slow smoke stops there. Use local coordinates, or set
`World3D.OriginCell` near the place of the action.

Within 1,024 m of the origin of the nodes, cameras also make their view matrix exactly as in 1.x (`RenderOrigin.CameraView`), so
those scenes do not change by a pixel.

## Tests

`RenderOriginTests` in the render tests draws one scene at the world's origin and 50 km out and compares the images, and moves the
origin in the middle of a TAA history. A part that starts to subtract the origin adds itself to `RenderOriginScene`.

Any render test runs with an origin forced on it, which is the quickest way to find what forgets it. Its golden is to match as before:

```bash
RENDER_ORIGIN=1024,-2048 just test-render-filter Water   # whole multiples of 1,024 m
```

`AWholeSceneLooksTheSameWithARenderOrigin` does that for a dozen scenes. One scene cannot match: in `tree-forest-g8e` the trees stand
near the world's origin and far from the forced one, so their branches sway in another phase.

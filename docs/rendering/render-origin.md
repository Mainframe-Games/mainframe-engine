# Render origin

A float steps by 4 mm at 50 km, which a view matrix turns into visible jitter. The GPU therefore gets positions relative to a
**render origin** near the camera ([#440](https://github.com/Mainframe-Games/mainframe-engine/issues/440),
[ADR 0323](../../memory/decisions/0323-world-coordinates.md), design in [World coordinates](../proposals/world-coordinates.md#the-render-origin)).

A game does nothing for it. Its entities, shaders and compute passes keep the coordinates of the world, and near the world's origin
every number is the same as without one.

## The rule

- Every `World3D` has one origin per frame, chosen by `RenderServer.PrepareFrame` from the camera of the view that draws it.
- It is zero until the camera is more than 1,024 m away along X or Z, then the multiple of 1,024 m nearest to the camera, and it stays
  there until the camera is more than 1,024 m away again. Moving back over the line does not move it.
- **It has no height.** Fog, clouds and water compare Y with a height of the world. A world is wide rather than tall; a game that
  climbs many kilometres sets `World3D.OriginCell`.
- **The CPU works in the coordinates of the world**: culling, picking, light selection and level of detail. Only what is written for a
  shader is relative. `RenderOrigin` has the arithmetic; its `View` makes the translation of a view matrix again from
  `position - origin`, because the matrix of the camera has already lost it.

## Who subtracts it

| Written for the GPU | Where |
| --- | --- |
| Camera, previous view-projection (motion vectors, TAA) | `FrameContext.Origin`, `WriteCamera`, `ViewHistory` |
| Lights and light clusters | `LightEnvironment.WriteUbo`, `LightClusters.Build` |
| Light probes, reflection probes, the terrain macro rectangle | `FrameContext.WriteCamera` |
| Instances a game's compute pass wrote (`GpuInstanceSource`) | `Mesh/InstancesRelative.vk.comp` copies the list, and last frame's, right after the `BeforeShadows` stage; `MultiMeshGpu` owns the copies and the draws bind them |
| Mesh instances, their previous transforms, shadow casters, multimeshes | `MeshInstanceData`, from `InstanceWriter`, `RenderCulling.PlaceCasters`, `MeshRenderer` and `MultiMeshGpu` |
| Shadow maps | `ShadowPlanner.Plan`: plans relative to the origin; the frustum of a `ShadowPass` stays in the coordinates of the world |
| Decals, Spine, 3D text, particles | Their model matrix, or the box of the decal, where they fill it in |
| Debug lines and gizmos | Every vertex, while it is copied to the GPU, and only when the origin is not zero |
| The scene grids | A push constant; the analytic grid takes the origin modulo 1,000 cells for its near lines |
| Post effects | `PostCamera`: view, position and previous view-projection |
| Clouds | The drift in `FrameData.CloudField`: `FrameContext.WriteCamera` takes the origin off |
| Patterns fixed to the world | The shaders themselves, see [below](#patterns) |

When the origin moves, the kept shadow maps are all drawn again in that frame, and a multimesh writes its instances again.

The texels of the cascades stay fixed in the world (`ShadowMath.SphereLightMatrix`), so no shadow's edge moves with the origin.

## A game's own shaders

[Surface shaders](../shaders/shaders.md#writing-shaders) see the world: `modelMatrix`, `viewMatrix`, `invViewMatrix`, `nodePositionWorld`
and `cameraPositionWorld` have the origin added, so a pattern over the ground stays where it is and a global parameter with a place in it
compares as before. The code generated around `vertex()` and `fragment()` (`SurfaceShaderCompiler`) works with relative positions and only
adds the origin to what the game reads. What comes back is made relative again:

- `v.vertex` in model space never goes through world coordinates, so a mesh with a `ShaderMaterial` is as steady at 50 km as any other.
- With `[worldVertexCoords]`, vertices are places in the world, in steps of 4 mm at 50 km.
- `modelViewMatrix`, `nodePositionView` and the view-space `s.vertex` are exact. Prefer them to `viewMatrix` times a world position.

A compute pass has no origin either. The copy of its instances costs 84 bytes each on the GPU, twice with `PreviousInstances`,
and only while the origin is not zero.

## Patterns

Waves, wind, noise and textures laid over the ground read the position as a coordinate, and would jump when the origin moves. The
origin is in the frame block (`frame.renderOrigin`), and `include/frame.slang` has two ways to put it back:

| Pattern | Write | Precision |
| --- | --- | --- |
| Slow and never repeating: gusts, macro noise, moss | `originToWorld(p)`, `originToWorldXZ(p.xz)` | 4 mm at 50 km |
| Repeating, `k` times per metre: textures, waves, stripes | `p.xz * k + renderOriginUv(k)`, or `renderOriginTurns(k)` for a direction | Exact |

- **Hex tiling** (`include/hex_tiling.slang`) hashes the number of its cell, so it takes the origin both ways.
- **Hashes** give another value after one changed bit, and each GPU's compiler rounds sums in its own way. So they take whole numbers
  (`include/instance_hash.slang`): the origin of the instance in the world in 1/16 m, and for the wind phase of a branch also the bits of
  its pivot as the mesh has it. The tint and the sway of a tree then stay the same in every pass and after every move.
- **The shadow casters** have no frame block: the origin comes with the light's matrix in set 0.
- **The CPU mirrors** (`OceanWaves`, `CloudField`) work in the coordinates of the world, as the shaders do after this.

A shader that takes a direction from two points subtracts them before it adds the camera's position. Volumetric fog and clouds did not,
and their rays were off by a thousandth of a radian a kilometre from the origin.

Comparing whole scenes also found that contact shadows were missing beside the sky, near the origin too: the filtered lookup mixed in
the sky's depth. Leaves had a white fringe against the sky, which is gone.

## What it does not fix

What the CPU computes in the coordinates of the world keeps the precision of those: at 50 km an entity without a [`WorldCell`](../engine/transforms.md#cells) moves in steps of 4 mm, and so do
particles simulated in world coordinates, on the CPU and the GPU. Slow smoke stops there. Use local coordinates, or set
`World3D.OriginCell` near the place of the action, best at a cut: entities stay where they are, but positions that were kept from before are relative to the old cell.

Within 1,024 m of the origin of the world, cameras also make their view matrix exactly as in 1.x (`RenderOrigin.CameraView`), so
those scenes do not change by a pixel.

## Tests

`RenderOriginTests` in the render tests draws one scene at the world's origin and 50 km out and compares the images, and moves the
origin in the middle of a TAA history. A part that starts to subtract the origin adds itself to `RenderOriginScene`.

Any render test runs with an origin forced on it, which is the quickest way to find what forgets it. Its golden is to match as before:

```bash
RENDER_ORIGIN=1024,-2048 just test-render-filter Water   # whole multiples of 1,024 m
```

`AWholeSceneLooksTheSameWithARenderOrigin` does that for a dozen scenes.

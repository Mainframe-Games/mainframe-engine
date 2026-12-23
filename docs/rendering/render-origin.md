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

When the origin moves, the kept shadow maps are all drawn again in that frame, and a multimesh writes its instances again.

**Still to do:** GPU instance sources (a game's kernel writes world transforms), water and ocean, clouds, volumetric fog, and patterns
fixed to the world (wind, waves, hex tiling, world-space UVs).

## What it does not fix

What the CPU computes in the coordinates of the nodes keeps the precision of those: at 50 km a node moves in steps of 4 mm, and so do
particles simulated in world coordinates, on the CPU and the GPU. Slow smoke stops there. Use local coordinates, or set
`World3D.OriginCell` near the place of the action.

Within 1,024 m of the origin of the nodes, cameras also make their view matrix exactly as in 1.x (`RenderOrigin.CameraView`), so
those scenes do not change by a pixel.

## Tests

`RenderOriginTests` in the render tests draws one scene at the world's origin and 50 km out and compares the images, and moves the
origin in the middle of a TAA history. A part that starts to subtract the origin adds itself to `RenderOriginScene`.

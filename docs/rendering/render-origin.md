# Render origin

A float steps by 4 mm at 50 km, which a view matrix turns into visible jitter. The GPU therefore gets positions relative to a
**render origin** near the camera ([#440](https://github.com/Mainframe-Games/mainframe-engine/issues/440),
[ADR 0323](../../memory/decisions/0323-world-coordinates.md), design in [World coordinates](../proposals/world-coordinates.md#the-render-origin)).

**It is off** (`RenderServer.FollowsCamera`, internal) until everything in the second table below subtracts it. Until then the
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

When the origin moves, the kept shadow maps are all drawn again in that frame, and a multimesh writes its instances again.

| Still in the coordinates of the nodes |
| --- |
| Spine, 3D text, particles, debug lines, gizmos, the grid, decals |
| Skinned meshes drawn from a GPU source, GPU instance sources |
| Water and ocean, clouds, sky, volumetric fog, reflections |
| Patterns fixed to the world: wind, waves, hex tiling, world-space UVs |

## Tests

`RenderOriginTests` in the render tests draws one scene at the world's origin and 50 km out and compares the images, and moves the
origin in the middle of a TAA history. A part that starts to subtract the origin adds itself to `RenderOriginScene`.

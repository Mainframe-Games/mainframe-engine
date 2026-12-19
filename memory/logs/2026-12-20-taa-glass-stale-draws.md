---
summary: >-
  The Demo crashed leaving Basic 3D for a scene without mesh geometry (Particles): TAA's glass depth and velocity pass drew
  the main view's last-frame draws, whose meshes and materials the scene change had freed (null descriptor set, then a
  NullReferenceException in MeshRenderer.BindMesh). MeshRenderer now records a view's draws only in the frame that
  prepared it.
---

# 2026-12-20: TAA's glass pass no longer draws a freed scene's glass

Branch `fix/translucent-velocity-null-set`. Small fix, no plan.

## Cause

`RenderServer` prepares the main view (`MeshRenderer.Prepare`) only while the world has geometry and a camera; a view not
prepared keeps the last frame's draw items. Every other reader got a null `MeshRenderer` in that case and drew nothing,
but #293's glass pass is pulled by TAA (`ITranslucentDepthAndVelocity`) and read `_mainDraws` whenever the prepass ran.
After a scene change into a world without `GeometryInstance3D`s (the Demo's Particles scene) the items pointed at the
freed scene's released `MeshGpu` (no vertices) and `MaterialGpu` (no set). Found with logging: the bad item's view was
prepared the frame before (`PreparedFrame` one behind `CurrentFrame`), its mesh released by `SceneTree.FreeCurrentScene`.

## What changed

- `MeshRenderer.IsStale(view)`: `DrawList` (scene and object-ID draws), `DrawDepthAndVelocity` (prepass and glass) and
  `HasTranslucentDepthAndVelocity` (now an instance method) skip a view not prepared this frame.
- Host scene `taa-glass-scene-change`, render test `LeavingAGlassSceneForOneWithoutGeometryDrawsNoFreedGlass` (crashed
  before the fix).

## Why there

Unreal builds a view's visibility and mesh draw lists per frame and never reads last frame's; the check makes the mesh
renderer hold that rule for every caller instead of each render-server path guarding its own.

## State changes

None.

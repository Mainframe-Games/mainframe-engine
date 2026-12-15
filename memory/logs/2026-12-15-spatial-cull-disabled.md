---
summary: >-
  Issue #262 (Cull.Disabled spatial shaders hide back faces) does not reproduce on main (= v1.2.2): every spatial pass
  keys its pipeline with the shader's cull mode. Added the spatial-cull render tests (colour with and without the
  prepass, picking, shadows) and a pipeline-key assertion as the regression guard; no engine code changed.
---

# 2026-12-15: spatial shaders with Cull.Disabled (issue #262)

Branch `fix/spatial-cull-disabled`. Small change, no plan.

## What changed

- Render test `SpatialCullTests` (`spatial-cull`, `spatial-cull-taa`), scene `SpatialCullScene`, shader
  `Tests/MainframeEngine.RenderTests.Host/Assets/Shaders/spatial_two_sided.slang` (opaque, `[cull(Cull.Disabled)]`):
  four quads wound clockwise towards the camera and the sun — the shader as a material override, the same shader as an
  `ArrayMesh` surface's own material (the game's path), a `DoubleSided` standard material, and a single-sided control.
  Checks: the three two-sided quads draw (pixels), are picked (object-ID pass, scene self-check) and cast shadows on the
  wall (pixels); the control does none of these. moltenvk goldens recorded and inspected; no lavapipe goldens (Docker was
  not running), so CI writes them as pending and runs every other check.
- `SurfaceShaderTests.ShaderMaterialTakesTheSpatialShadersRenderState`: the colour, prepass and ID pipeline keys carry
  `Cull.Disabled`.
- `docs/design/testing.md`, `docs/design/materials-and-meshes.md`: the new scenes.

## Findings

- The cull mode reaches every spatial pass from one place: `ShaderMaterial.RenderState` (the layout's `cull`) →
  `MaterialGpu.State` → `PipelineKey.ForMaterial` (`EffectiveCull`) → `CreateSpatialPipeline` for the colour, depth
  prepass and ID passes, and `CasterKey`/`SpatialCasterPipeline` for both shadow casters. Nothing culls back faces
  regardless of the mode.
- Mutation checks: forcing back-face culling in the spatial colour pass, the ID pass or the casters fails the new tests
  (golden diff, pick self-check, golden diff). Culling only in the depth prepass does not change the frame: an opaque
  prepassed surface's colour pass tests LESS_OR_EQUAL without writing, so it still draws over the farther depth. The
  issue's guessed mechanism could not hide a surface.
- Also drawn correctly, in throwaway scenes not committed: TAAU at 0.75 scale, `[alpha(Alpha.Blend)]`, an empty
  `struct Material {}`, Walkaway's `sea.slang` before and after its commit `a45ac24` (blended and opaque,
  `[worldVertexCoords]`, CUSTOM0) on the old four-quad 20 km skirt and on a tessellated one, camera 400 m up with
  near 0.5 / far 12 000.
- One visible effect of a back face: `Cull.Disabled` (like `DoubleSided`) lights it with the flipped normal. Walkaway's
  skirt had +Y normals on triangles facing −Y, so from above a flat grey `fragment()` is lit as facing down (sky from
  below only, near black). That may be what read as "not drawn" over the dark sea floor; not confirmed in the game.

## Dead ends

- Looked for a pass building its pipeline with a fixed cull mode (prepass, shadow, ID, extra pass): none.

## Verified

- `just build`, Release `-warnaserror -p:CompileShaders=false`, `just format-check`, `just shaders-check`,
  `just workflow-check`: pass.
- `just test`: 4000 passed (5 skipped). `just test-render` (moltenvk): 259/259, existing goldens unchanged.

## Not verified

- The game itself with the skirt winding reverted (not run; outside this repo).
- lavapipe goldens for the new scenes.

## State changes

- None.

## Next

- If Walkaway still shows a missing back face with its winding reverted, reopen #262 with a frame and the scene setup.

# Plan: reversed-Z depth for every main view

**Status:** shipped (2026-12-05; PR open, log [2026-12-05-reversed-z](../logs/2026-12-05-reversed-z.md))
**Docs:** [Coordinate conventions](../../docs/design/coordinate-conventions.md) (the Depth table: "Reversed-Z is
deferred"), [ADR 0004](../decisions/0004-renderer-stabilization-defaults.md) (item 3, the deferral this ends),
[ADR 0285](../decisions/0285-s6-vulkan-1-1-baseline.md) (depth format fallbacks down to D16),
[Post-processing](../../docs/design/post-processing.md) (prepass, sky EQUAL, TAA), [Shaders](../../docs/design/shaders.md)
(`linearizeDepth`, depth bias), [Materials and meshes](../../docs/design/materials-and-meshes.md) (compare ops,
`Frustum`), [Scene grid](../../docs/design/scene-grid.md), [Gizmos](../../docs/design/gizmos.md),
[Testing](../../docs/design/testing.md).
**Started:** 2026-12-05, branch `feature/reversed-z` (worktree `mainframe-engine-reversed-z`)

## Goal

Every camera that renders into the main or a sub-viewport's depth buffer writes reversed depth: 1 at the near plane, 0
at the far plane, cleared to 0, tested with `Greater` / `GreaterOrEqual`. With the D32 float depth the engine picks, the
error then grows in proportion to distance instead of with its square: at 1 km with a 0.3 m near plane it is about
0.1 mm instead of 20 cm. This is the only convention; there is no setting to keep standard depth (the owner's decision,
2026-12-05: an option would double every depth path and its tests for no benefit).

No shader or C# outside one place knows which way depth runs: a C# `DepthConvention` and a Slang `depth.slang` hold the
clear value, the compare ops, the sky test, "nearer of two depths" and linearisation, and every site uses them. Shadow
maps keep standard depth (their own matrices, clears, comparison sampler and bias; they never sample the main depth).

Found by: solarpunk-colonysim's crowd spike. In its mid view (camera near 0.3 m, far 9 km) window glass and trim 2–6 cm
in front of the walls z-fight from about 300 m out; the same still frame with near 3 m is clean (about 5 % of pixels
differ, almost all windows). The owner has seen the same flicker in the Demo.

## Not in scope

- A project or engine setting to keep standard depth (decided against, see Goal).
- Infinite-far projections. Reversed-Z makes them possible; `Frustum` and `ShadowMath.SliceSphere` would need work
  first. A later plan if a game needs one.
- Shadow maps: they stay standard (`ShadowSystem`, `ShadowMath` projections, `ClearDepthToFar`, the comparison sampler).
- Precision on D24/D16 fallback devices (ADR 0285: Android may get D16). Reversed-Z gains nothing there and loses
  nothing; no format change.
- solarpunk-colonysim's crowd moving to this engine (its own branch; checked once by hand, step 9).
- `docs/milestones.md` and `memory/context/current-state.md` (state sync, not feature branches).
- Pushing, PRs, merging: only when the owner asks.

## Steps

- [x] 1. **ADR 0288: reversed-Z always.** Records the convention, why there is no opt-out, that shadows stay standard,
  and that it supersedes ADR 0004 item 3 (and answers ADR 0285's D16 note). Verified by: `check.sh` (links, ADR rules).
- [x] 2. **A failing render test first.** `ReversedDepthResolvesDistantLayers` (new scene `depth-precision`): a camera
  with near 0.05 m looks at a 20 m wall 1.5 km away with a differently coloured 20 m panel 2 cm in front of it, still,
  no TAA. The panel must cover its whole rectangle: no wall-coloured pixels inside it (allowing a 2-pixel border for
  edges). Verified by: it fails on today's standard depth (z-fighting pixels counted in the failure message), before
  any other change.
- [x] 3. **One place for the convention.** C# `DepthConvention` (internal, `Src/Rendering/`): `Near = 1`, `Far = 0`,
  `Closer = CompareOp.Greater`, `CloserOrEqual = CompareOp.GreaterOrEqual`, `BiasTowardsCamera(constant, slope)`
  (positive under reversed-Z), `ClearValue`. Slang `include/depth.slang` (imported by `frame.slang`): `kDepthNear`,
  `kDepthFar`, `isSky(d)`, `nearerDepth(a, b)`, `linearizeDepth` and `afterPostLineDepth` moved here. Verified by: unit
  tests of the C# values; `just shaders` builds with the include and nothing uses it yet (no output change).
- [x] 4. **Projections and CPU depth maths.** `PerspectiveCamera` and `OrthographicCamera` (and through them `Camera3D`,
  `Camera2D`, the editor camera) multiply their projection by the z-flip (`z' = w − z`), so near maps to 1 and far to 0.
  `FrameData.ClipPlanes` recovers near/far from the reversed matrix (it feeds `frame.clip`, `PostCamera`,
  `SubViewportPost` and `ShadowPlanner`). `Frustum` keeps working (its near and far planes swap); `CopyPlanes` keeps
  index 4 = near, 5 = far for `Camera3D.GetFrustumPlanes`. `ShadowMath.SliceSphere` unprojects NDC z 1 (near) and 0
  (far); comments fixed. Verified by: unit tests updated and passing: `CameraTests` (near → 1, far → 0),
  `FrameDataTests.ClipPlanesAreRecovered…` (perspective and ortho), `BoundsAndCullingTests`, `Camera3DRayTests` (plane
  order), `ShadowMathTests.SliceSphere`, `SsaoTests`, `TaaTests.ViewDepths`, `PostProcessingTests` (jitter keeps z).
- [x] 5. **Clears, compare ops, bias, conservative depth.** Through `DepthConvention`: the four main-view clears
  (`VulkanRenderer.Presentation.cs` scene pass, `RenderTarget` default, `ScenePrepass`, `RenderServer` sub-viewport);
  the `PipelineBuilder.DepthCompare` default (which `SpineRenderer` and the line `SceneGrid` use without saying so);
  `MeshRenderer` main and prepass pipelines (`Equal` for prepassed cutouts stays); `MeshRenderer.Spatial` (depth pass,
  colour pass and the overlay bias, whose sign flips); `SceneGridAnalytic`, `GizmoRenderer`, `DebugLinesRenderer`,
  `ParticleRenderer`, `Text3DRenderer` (main and ID passes). The shaders that write conservative depth switch
  `SV_DepthLessEqual` to `SV_DepthGreaterEqual` (`DebugLines`, `Gizmo`, `SceneGrid`, `GridAnalytic`). Shadow pipelines,
  clears and sampler untouched. Verified by: `grep` finds no `CompareOp.Less`/`LessOrEqual` or depth clear of `1f`
  outside `Src/Rendering/Shadows/` and `DepthConvention`; the render-test validation gate is clean.
- [x] 6. **Shaders that read depth.** Through `depth.slang`: the prepass sky triangle at `kDepthFar`
  (`PrepassSky.vk.vert`); every sky test (`gtao.slang` `kGtaoSkyDepth`, `Gtao`, `GtaoUpsample`, `ContactShadows`,
  `LightShaftsMask`, `VolumetricFogComposite`, `VolumetricFogMarch`, `VolumetricFogTemporal`, `Water/SceneCopy`) to
  `isSky`; TAA's nearest-of-3×3 pick to `nearerDepth`; `volumetricRay`'s origin at `kDepthNear`; the gizmo and grid
  vertex shaders' near/far clipping; `linearizeDepth`, `afterPostLineDepth`, `DebugLines.pulledDepth`,
  `GridAnalytic.gridDepth` and the `SceneGrid` fade. The generic unprojections (GTAO, contact shadows, DOF, volumetric
  fog, TAA view depth, water) need no formula change; each is checked against a reversed matrix in its unit test.
  Verified by: `just shaders` and `just shaders-check`; `grep` finds no raw depth constant `1.0`/`0.0` compared with a
  sampled depth outside `depth.slang`; step 2's test passes.
- [x] 7. **Game surface shaders.** `mainframe.spatial` documents that `fragCoord.z` is reversed and exports
  `linearDepth(fragCoord.z)`. The engine's and examples' committed surface shaders are rebuilt (`just canvas-shaders`);
  the Demo, Neon and Forest shaders are searched for raw depth use and moved to the helper. Verified by: `just
  shaders-check`; the `spatial-shaders` render tests pass.
  Done: no Demo, Neon, template or render-test surface shader reads depth (only `depthDraw(...)` attributes); 20
  surface shaders rebuilt; `mainframe.math` gains `DEPTH_NEAR`, `DEPTH_FAR` and `linearDepth(depth, projection)`.
- [x] 8. **Goldens.** `just test-render` on MoltenVK; the scenes that differ are expected to be the depth-sensitive ones
  (grid, gizmos, lines, SSAO, contact shadows, TAA/TAAU, DOF, light shafts, volumetric fog, water, prepass EQUAL scenes)
  and only by precision-level amounts. `just golden-update`, then `just render-tests-linux` for the lavapipe goldens.
  Verified by: both suites green; every changed golden listed here with the reason, and the owner inspects the PNGs
  (a human check) before commit.
  MoltenVK (2026-12-05): 251 of 253 passed on the first run, `DepthPrecisionTests` among them. The two failures were
  the same z-tie: a `Grid3D` coplanar with a floor plane at y = 0, which standard depth's rounding hid under the floor
  and reversed depth's rounding shows on it. Updated `moltenvk/shadow-lights_frame0020.png`
  (`EveryLightTypeCastsShadowsAtOnce`, 1.2 % of pixels, all grid lines) and `moltenvk/spine_frame0060.png` (recorded by
  `SpineRendersCleanlyAndMatchesGolden`, compared by `SpineAtASmallSpineScaleRendersTheSamePose`; 0.09 %, grid lines
  near the camera, the pose unchanged). Then 253 of 253. Lavapipe (`just render-tests-linux`): 251 of 253; the same
  grid z-tie in `spine_frame0060.png` (0.14 %) and in `editor-viewport-tools_frame0040.png` (1.6 %: lavapipe's old
  golden hid the editor grid under the floor at its height, which the MoltenVK golden and `scene-grid.md` show on it;
  reversed depth makes lavapipe match). Both lavapipe goldens taken from that run (the `spine` frame is pixel-identical
  to `spine-small-scale`'s); the four affected tests plus `DepthPrecisionTests` then 7 of 7 on lavapipe. Owner: inspect
  the four changed PNGs before commit.
- [x] 9. **By hand.** `just demo-screenshots` compared with `main`'s; `just qa-editor` (grid, gizmos, selection
  outlines, picking in the editor viewport and the 2D view); the solarpunk crowd's still mid view at near 0.3 built
  against this branch in a scratch checkout (not committed) shows clean windows. Verified by: the screenshots and the
  crowd frame noted here; the editor QA script passes.
  Crowd (2026-12-05, a throwaway engine = the crowd's engine commit `e0e1a37d` plus this branch's diff, deleted after):
  in the still mid view, pixels differing by more than 16 between near 0.3 and near 3 went from 9.66 % (standard) to
  1.23 % (reversed); windows and kerbs no longer change. What remains is one horizontal band where a shadow cascade
  split moves with the near plane, not z-fighting.
  Demo screenshots (2026-12-05) against the committed ones (2026-11-03): static scenes within 0.12 %; the animated ones
  (physics, particles, navigation, animation) differ by their motion and newer tabs, depth, shadows, grids and
  particles all correct; the committed images restored, not updated. `just qa-editor` here and on `main`: the same
  errors (two `gizmo-drag` steps fail on both because the update dialog from step 187 still covers the viewport at the
  box select, a QA script issue outside this plan) and captures within about 1 % (fps counter, log times), gizmos,
  outlines and grid alike.
- [x] 10. **Docs.** `coordinate-conventions.md` (the Depth table, the stale grid note), `post-processing.md`,
  `color-pipeline.md` (light-shaft mask), `vulkan-renderer.md` (depth formats incl. X8D24/D16, "depth 1"), `gizmos.md`,
  `scene-grid.md`, `shaders.md` (`depth.slang`, `linearDepth`, bias), `materials-and-meshes.md` (compare ops, bias,
  `Frustum`), `testing.md` (the new test). Verified by: `check.sh`.
- [x] 11. **Gates.** `just build`; Release `-warnaserror -p:CompileShaders=false`; `just test`; `just test-render`;
  `just format-check`; `just shaders-check`; `check.sh`. Commit on `feature/reversed-z` only when the owner asks; no
  push. Verified by: each exit code 0, the output noted here.

  Gates (2026-12-05): `just build` 0 warnings; Release `-warnaserror -p:CompileShaders=false` 0 warnings; `just test`
  3791 + 1796 + 464 passed, 0 failed; `just test-render` 253 of 253 (MoltenVK); `just format-check`, `just shaders-check`
  and `check.sh` ok. The owner inspected the goldens and asked for the commit and PR.

## Done when

- `CameraTests` shows a perspective camera's near plane at depth 1 and far plane at 0.
- `ReversedDepthResolvesDistantLayers` failed before the change and passes after.
- Outside `Src/Rendering/Shadows/`, no C# depth clear or compare op is written out by hand; everything goes through
  `DepthConvention`, and no shader compares a sampled depth with a literal outside `depth.slang`.
- `just test-render` passes on MoltenVK and lavapipe with every changed golden listed and inspected.
- The gates in step 11 pass; ADR 0288 exists; the docs in step 10 describe reversed depth.
- `docs/milestones.md` and `memory/context/current-state.md` are unchanged; nothing is pushed.

## Open questions

- Orthographic 2D cameras (`Camera2D`, the editor's 2D view) go reversed too, so there is one convention (proposed).
  Owner.
- Does a game ship surface shaders that read `fragCoord.z` raw? Their behaviour changes; the helper and the ADR say so.
  Found in step 7 for the engine's own examples; games outside this repo are told in the release notes. Owner.
- Should this land before or after GPU-driven rendering phase 2 on `feature/gpu-driven-rendering`? Phase 4's depth
  pyramid wants reversed depth (max instead of min). Owner.

---
summary: >-
  #309: VisibilityRangeBeginMargin/EndMargin and VisibilityRangeFadeMode.Self dither a node in and out over a band of
  ± the margin around each end of its visibility range, in the scene, the depth prepass and the shadow maps, so a node
  and its far stand-in keep complementary pixels instead of swapping in one frame.
---

# 2026-12-20: dithered cross-fade at VisibilityRangeBegin/End

Branch `claude/visibility-range-fade-d7f291`. Medium work; plan `memory/plans/2026-12-20-visibility-range-fade.md`
(pre-approved, the owner is away). Asked by solarpunk-colonysim#36: building shells, lamp posts and lamp heads popped.

## What changed

- `GeometryInstance3D`: `VisibilityRangeBeginMargin`, `VisibilityRangeEndMargin`, `VisibilityRangeFadeMode`
  (`Disabled` default, `Self`), `VisibilityFade(distance, …)` (pure), `GetVisibilityFade`; `IsInVisibilityRange`
  widens by the margins with `Self`. Godot's names and centred bands.
- `include/visibility_fade.slang` (the keep test, the Bayer threshold `alpha_dither.slang` now shares, the push blocks);
  specialization constant `kFade` in `Mesh.vk.frag`, `MeshDepth.vk.frag` and the four `Shadow*.vk.frag`.
- `MeshRenderer`: fading items (single instances, `PipelineKey.SupportsFade` sets) carry the pair, draw alone with the
  `PipelineKey.Fade` pipelines and push it (scene layout offset 0); the prepass and the scene pass both dither, the
  scene pass also EQUAL after a prepass; casters likewise (`ShadowCasterItem.Fades`, `CasterKey` fade bit,
  `GetInstancedCasterPipeline(fade)`). `MeshDrawStats.FadingSurfaceInstances`.
- `ShadowSystem`: caster layouts hold the pair at 80 (`CasterFadePushOffset`; 2D: a fragment-only range, point: the one
  range grows to 96); every shadow pass pushes `(1, 0)` (`PushCasterFade`), as every mesh pass does.
- Tests: `VisibilityRangeFadeTests` (unit), `VisibilityFadeTests` (render: golden `visibility-fade_frame0006`, the
  pair's pixels checked without and with TAA, 0 B per frame).
- Docs: `rendering-features.md#visibility-range-fade-309`, `materials-and-meshes.md`, README, the landing page.

## Dead ends

- Per-instance data: `MeshInstanceData` has no spare word (decal mask full at 32 decals; `INSTANCE_ID`/`INSTANCE_CUSTOM`
  belong to spatial shaders), and growing it breaks the `GpuInstanceSource` 21-word contract compute kernels write.
  A new varying would have to reach every fragment shader `Mesh.vk.vert` feeds (terrain too). Per-draw pushes need
  neither.
- EQUAL without the discard after the prepass (as cutouts do): the render test's two identical boxes showed the later
  one covering every pixel. A coplanar stand-in passes EQUAL on the other's pixels, so the scene pass keeps the discard
  at the same per-frame threshold.
- One push range per stage: Vulkan refuses a stage in two ranges, so the point layouts grow their one range instead of
  adding a second.
- Validation treats a push block read under a false specialization constant as a use: without a first push per pass,
  every non-fading draw reported "push constants not set".

## Not done

- No `Dependencies` mode, no hysteresis with `Disabled`, no fade for multimeshes, foliage, terrain, water, impostors or
  spatial shaders (they switch at the outer band edges).
- Full `just test-render` and the lavapipe golden are phase 2 (CI); filtered render tests (Shadow, Lod, Taa, Spine,
  Skinned, Decal, Billboard, VisibilityFade: 70) pass on moltenvk.

## State changes

- `current-state.md`: rendering features: visibility ranges dither-fade (`VisibilityRangeFadeMode.Self`, margins) in the
  scene, prepass and shadows (#309).

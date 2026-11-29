# ADR 0285 — S6: the renderer moves to the Vulkan 1.1 baseline (SPIR-V 1.3, three limits fixed, one point-shadow cube array)

- **Date:** 2026-11-29
- **Status:** accepted
- **Docs:** docs/design/future/mobile.md#rendering, docs/design/future/mobile.md#m120--spikes,
  docs/design/shadow-system.md#point-lights, docs/design/rendering-features.md#binding-budget,
  memory/plans/2026-11-29-m12-0-spikes.md, memory/plans/2026-11-29-abp2022-limits.md

## Context

M12.0's spike S6 asks whether the renderer runs at the Android baseline: shaders at SPIR-V 1.3 (Vulkan 1.1), and the
render tests under the Khronos Profiles layer emulating `VP_ANDROID_baseline_2022` (ABP 2022), with 0 profile and
validation errors and unchanged goldens ([ADR 0100](0100-mobile-strategy.md)). Spike branch `spike/m12-s6-vulkan-1-1`
(not merged), on .NET 11 ([ADR 0284](0284-dotnet-11.md)), on an Apple M5 (MoltenVK 1.4.1) with Vulkan SDK 1.4.341.1,
and on lavapipe in Docker.

## Findings

- **Shaders: go.** All 124 engine shaders and all 20 surface shaders (192 SPIR-V files) compile to SPIR-V 1.3 and pass
  `spirv-val --target-env vulkan1.1`. No shader uses a SPIR-V 1.4+ feature.
  - The flag is `slangc -profile spirv_1_3`. `-capability spirv_1_3` only adds a capability and still emits SPIR-V
    1.5. The proposal's `--target-env=vulkan1.1` is glslc syntax.
  - Surface-shader locks hash sources, not flags: the switch needs `SurfaceShaderBuild.Revision` bumped (1 → 2).
- **Goldens: unchanged.** With SPIR-V 1.3 the render tests pass 252/252 on MoltenVK, validation-clean, and 250/252 on
  lavapipe. The two lavapipe failures (`physics` and `physics-debug` at frame 150: two boxes settle at another angle)
  fail the same way on the .NET 11 commit without the shader change: x64 physics after contact moved with .NET 11
  ([ADR 0284](0284-dotnet-11.md)), and those goldens are re-recorded with it.
- **Host code: go.** The device enables only Vulkan 1.0 features, and no Vulkan 1.2 core command or structure is used
  (no render pass 2, timeline semaphores, host query reset, descriptor indexing or 1.2 image layouts).
- **Three violations under ABP 2022 limits** (real on a baseline device):
  1. **Main depth format.** `VulkanRenderer.FindDepthFormat` tries D32, D32S8 and D24S8 and throws. ABP 2022
     guarantees only `D16_UNORM` as a depth attachment, and core Vulkan only "`X8_D24` or `D32_SFLOAT`". Fix: add
     `X8D24UnormPack32` and `D16Unorm` (with a precision note: D16 needs a tighter near/far or reversed Z).
  2. **Sampled images per stage: 17–18 > 16.** The lit pipelines (`Mesh.frag`: frame set 7, shadows 6, material 4;
     spatial shaders reach 18) exceed `maxPerStageDescriptorSampledImages`; `TerrainSplat` is at exactly 16. 588
     pipeline-layout errors over the suite. Fix: the four point-shadow cubes become one `SamplerCubeArray`
     (`imageCubeArray` is in ABP 2022), which saves 3 in every lit stage; then a budget test.
  3. **Vertex input locations 16 and 17.** Spatial shaders bind `INSTANCE_CUSTOM`/`INSTANCE_ID` at 16/17; ABP 2022's
     `maxVertexInputAttributes` is 16. Fix: move them to 14/15, which spatial pipelines leave free.
- **Profiles layer artifacts, not device risks:**
  - The profile's format table is treated by the layer as complete, so `SIMULATE_FORMATS_BIT` hides formats core
    Vulkan guarantees as "one of" (`D24_UNORM_S8_UINT` or `D32_SFLOAT_S8_UINT` for stencil), drops vertex-buffer
    support for `R32G32B32(A32)_SFLOAT` (mandatory in core) and cannot express `FORMAT_FEATURE_2` bits (depth
    comparison). Formats are audited by hand instead: every format the engine renders to or samples is in ABP 2022
    with the features it uses (R32F images are sampled with nearest filtering), except `B10G11R11_UFLOAT`, which is
    sampled-only there.
  - `VK_INSTANCE_LAYERS` makes the loader report a warning through debug utils, which the validation gate counts.

## Decision

- **Go:** the renderer's baseline becomes Vulkan 1.1 + feature checks, as the proposal says. Instance `apiVersion`
  stays 1.2.
- The three violations are fixed now (branch `feature/abp2022-limits`), not in M12.3:
  1. `VulkanRenderer.ChooseSceneDepthFormat`: D32, D32S8, D24S8, X8D24, then D16, and the format must also be
     sampleable (SSAO and the post effects read the scene depth). `SceneDepthFormatTests`.
  2. **The point shadows are one cube array** (`SamplerCubeArrayShadow`, binding 3 of the shadow set; cube c is
     layers 6c to 6c + 5). A cube array has one size, so every shadowed point light takes the largest resolution among
     them (the owner's choice, 2026-11-29). The device requires `imageCubeArray`. The lit fragment stage drops from 17
     sampled images to 14 (samplers 14 → 11), terrain splat from 16 to 14.
     `ImageBasedLightingTests.FragmentStageStaysWithinTheBindingBudget` now counts the terrain macro texture, which
     it had missed (it claimed 16 while the layouts held 17).
  3. Spatial shaders read `INSTANCE_CUSTOM`/`INSTANCE_ID` at locations 14/15 (were 16/17).
- The `profiles` CI job simulates the API version, features and properties (`SIMULATE_API_VERSION_BIT`,
  `SIMULATE_FEATURES_BIT`, `SIMULATE_PROPERTIES_BIT`), not formats; the validation gate ignores the loader's
  `VK_INSTANCE_LAYERS` notice in that job. Formats get a unit test against the profile JSON.
- `B10G11R11` as an HDR render target (M12.3) is a `RenderCapabilities` flag, not a baseline feature.
- Shaders move to SPIR-V 1.3 now, with the fixes (the owner's call, 2026-11-29): one set for every platform,
  `slangc -profile spirv_1_3` and `spirv-val --target-env vulkan1.1`, `SurfaceShaderBuild.Revision` 2. With it the
  render suite under the profile is free of engine errors.

## Ruled out

- **Freeing IBL samplers instead** (irradiance as SH L2 in a UBO, the BRDF LUT as an analytic fit). Saves 2, which
  leaves spatial pipelines at exactly 16, and changes the ambient term of every lit golden.
- **Point shadows as cube faces in the 2D atlas** (Godot's approach). Saves 4 and keeps per-light resolution and the
  least memory, but needs seam filtering across faces: days of work, every point-shadow golden re-recorded.

- **Simulating formats with a patched profile.** Adding the core one-of formats by hand made the run pass further but
  left the vertex-buffer and flags2 gaps; a hand-kept profile drifts from Khronos'.
- **Keeping SPIR-V 1.5 and a second 1.3 set for mobile.** Nothing in the shaders needs 1.5.

## Consequences

- Mixed point-light resolutions cost memory: four lights with one at 2048 hold four 2048 cubes (384 MiB in D32,
  96 MiB in D16) where separate cubes held about 100 MiB. Mobile quality tiers cap `ShadowResolution` (M12.3).
- Scenes whose shadowed point lights share a resolution render exactly as before.

## Revisit when

- Memory from mixed point-light resolutions shows up in a real scene: point shadows move into the atlas then.

- A real 1.1-only Mali or Adreno device runs the render-test host (the S6 device row; no Android phone yet).
- ABP 2022 is superseded by a newer Android profile the engine targets.

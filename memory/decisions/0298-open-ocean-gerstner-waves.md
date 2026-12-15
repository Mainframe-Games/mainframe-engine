# ADR 0298 — Open ocean: WaterMaterial3D waves as a 12-wave Gerstner sum, displaced on an Ocean3D clipmap

- **Date:** 2026-12-15
- **Status:** accepted (owner decision on waves; questions 2–8 take the proposal's recommended answers, open to review)
- **Docs:** docs/design/water.md#open-ocean, memory/plans/2026-12-15-ocean-water.md, issue #258

## Context

Walkaway (`Mainframe-Games/solarpunk-colonysim#13`) draws its sea as one 40 km plane with `WaterMaterial3D`, seen from a
strategy camera at 70 m to 2300 m (#258). Beyond the lagoon the sea repeats (one normal map at two periodic scales, no
fade with distance), does not move (no displacement) and has no surf (a pond-sized shore band, and a foam threshold that
vanishes once the foam texture is mip-averaged). ADR 0149 listed "oceans, FFT or Gerstner waves, vertex displacement" as
water non-goals. ADR 0290 applies: a game asked, so the engine adds the hook.

## Decision

- **The ocean non-goal of ADR 0149 is lifted** for one water body, `Ocean3D`, and the `WaterMaterial3D` exports it needs.
  Rivers and ponds keep their look: every new export defaults off, and frames without them take the old shader paths.
- **Waves are a sum of 12 Gerstner waves** (owner, 2026-12-15), not FFT: deterministic, an exact CPU replica for queries
  (`OceanWaves`), no compute pass, and the same waves give the normals at every distance and the displacement up close.
  Wavelengths 0.72ⁱ of `WaveLength`, directions spread around `WorldEnvironment.WindDirection`, deep-water speeds rounded
  to whole turns per hour of the shader clock (which wraps at 3600 s), Finch's steepness so crests never loop.
- **Distance stability is filtering, not more texture:** waves and ripple layers fade by their pixel footprint and the
  slope they lose is added to α² (Toksvig); the ripple layers can be hex-tiled (`AntiTiling`, the terrain's hex-tiling
  moved to `include/hex_tiling.slang`); slow noise varies wave and ripple strength (`MacroVariation`); the foam threshold
  blends to its expected coverage once the foam texture is mip-averaged (`WaterTextures.FoamCoverage`); surf bands run
  over the column from the scene depth (`SurfFoamDepth`).
- **The new values live in the material block's unused foliage slots**: the UBO does not grow and set 2 gains no binding.
- **`Ocean3D` is a camera-centred geometry clipmap**: four ring meshes (the hole at each one-cell offset) and one full
  patch as `MultiMesh` instances, each level snapped to twice its spacing, skirts on each level's outer edge and each
  ring's hole edge, levels under a quarter pixel below the camera skipped. Its queries use the unfiltered waves on `SceneTree.ShaderTime`.
- **Answers taken for the proposal's questions 2–8** (recommended answers; the owner may overturn any):
  2. `WindResponse` defaults to 0: the wind sets the waves' direction only, so a new scene's sea is not flat because its
     `WindStrength` is 0.
  3. Hex-tiling is opt-in (`AntiTiling`), on both ripple layers.
  4. No shallow-water damping in G8c.11: waves pass over the lagoon and reef unchanged until a game asks (G8c.12).
  5. One grid per `Ocean3D`, following the viewport's active camera, until a game needs split screen.
  6. The clock is public: `SceneTree.ShaderTime` (read-only, wrapping at `ShaderTimePeriod`), advanced by `Engine` and
     `HeadlessHost` before the tree ticks.
  7. `Ocean3D`'s `ColumnDepth` is `FallbackDepth`; no physics ray per query.
  8. Distance-stable foam is ocean-only (any ocean export on); rivers and ponds keep their goldens.

## Ruled out

- FFT waves on the compute API (Tessendorf cascades): more waves at the same per-pixel cost, but the CPU queries would
  need a readback or a replica, and 12 Gerstner waves cover the issue (G8c.12 if not).
- A new ocean material: it would duplicate refraction, foam and lighting.
- The GPU Gems 2 block, fix-up and trim patches: four ring variants cover the same nesting with fewer pieces.

## Consequences

- A plain sea plane gets distance-stable normals and surf without a new node; `Ocean3D` adds swell and queries.
- `Water.vk.vert` carries the rest position to the fragment stage (a new varying every water fragment shader reads).
- Wave queries are within a few centimetres of the drawn surface (waves under a few pixels are not displaced).
- `Engine` advances the shader clock before the tree ticks instead of after: the rendered value is unchanged.
- `MultiMeshGpu` rewrites a multimesh's instance buffer in place when its instance count is unchanged (the grid moves
  whenever the camera crosses a snap; a new buffer each time allocated every frame).
- Surf bands hold up from 70 m to 2300 m: the scene copy keeps level 0's view depth in an `R32_SFLOAT` image (the
  copy pass's second target; set 3 binding 1, a sampled image without a sampler: one more image in the water-scene
  fragment stage, no more samplers). With only the chain's fp16 alpha the depth stepped 2 m at 2300 m, coarser than a
  surf column, and the surf vanished beyond about 200 m. Where a pixel spans more than a tenth of a band period the
  band's foam is averaged over 16 phases across the pixel (otherwise it aliases into the pixels that sample a band):
  up to 16 foam evaluations in far surf pixels, one elsewhere.
- With `AntiTiling` and waves, the strategy view costs about 11 ms more per 4K frame on an M-series GPU (MoltenVK);
  at 1080p the difference is inside the frame-time noise.

## Revisit when

- A game needs breaking waves, wakes, shallow-water damping or whitecaps (G8c.12), or split-screen oceans.
- 12 waves look repetitive at some view (FFT).

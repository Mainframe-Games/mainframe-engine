# Plan: Texture mip requests and the Textures panel (texture streaming phase 1)

**Status:** done, see [log](../logs/2026-12-15-texture-mip-requests.md)
**Docs:** [Texture streaming proposal](../../docs/design/future/texture-streaming.md) (phase 1; phases 2–3 stay
future), [Terrain](../../docs/design/terrain.md), [Dev overlay](../../docs/design/dev-overlay.md),
[Rendering features](../../docs/design/rendering-features.md), issue #264
**Started:** 2026-12-15

## Goal

The renderer works out, every frame the Textures panel is open, the finest mip level each material texture and each
terrain layer needs on screen, from texel density on the CPU. The dev overlay shows resident MB against what streaming
would keep resident, and per texture the full, resident and requested sizes. Nothing streams yet.

## Not in scope

- Phases 2–4: streaming `Texture2D`s and terrain arrays, the KTX2 reader, the residency planner, the budget keys,
  `TextureStreamingStats` as public API (they wait for #263's KTX2 loader).
- Spatial `ShaderMaterial`, UI, canvas, viewport and code-created textures (the proposal's non-goals).

## Steps

- [x] 1. `TextureMipRequest` (pure maths: metres per UV unit of a surface, texels per metre, pixels per metre,
  requested level, lookahead, chain bytes). Verified by: `TextureMipRequestTests` (the proposal's numeric scenarios).
- [x] 2. Metres per UV on `MeshGpu` per surface (computed at upload, kept by skinned views); per-texture request on
  `TextureGpu`; the per-node walk in `MeshRenderer.Prepare` (one call, after culling) when requests are on; camera
  speed lookahead for the main view in `RenderServer`. Verified by: the `texture-requests` render-host scene checks.
- [x] 3. Terrain: `TerrainData` chunk layer masks (weight > 8/255, lazy, invalidated by every splat write); per-layer
  requests on `TerrainSplatGpu` from tiling, band and the chunk's mask. Verified by: `TerrainChunkLayerMaskTests`,
  `TerrainLayerRequestUsesTilingAndBand`, the scene's terrain checks.
- [x] 4. Dev overlay `textures` panel (collapsed; requests run only while it is shown and expanded): resident and
  "streamed" MB, the ten largest textures, terrain layer rows. Verified by: `DevOverlayPanelsTests`, the showcase
  allocation gate (every panel expanded), the scene's allocation gate.
- [x] 5. Docs: the shipped part moves to `docs/design/texture-streaming.md` with Changes from the proposal; ADR 0302;
  dev-overlay, terrain, rendering-features (splat set 14 images / 12 samplers); landing page and README; log.
  Verified by: `just workflow-check`, `just docs-build` not required (docs-site generated).
- [x] 6. Gates. Verified by: the gates in `.agents/workflow.md` pass.

## Done when

- `TextureMipRequestTests`, the terrain mask tests and the `texture-requests` render test pass, its allocation gate is
  0 B with the Textures panel expanded.
- Every gate in `.agents/workflow.md` passes, and the PR body lists the open-question answers taken.

## Open questions

- Answered with the proposal's recommendation: phase 1 ships alone (question 2); lookahead 0.5 s and the 2 s window
  are constants (question 7).

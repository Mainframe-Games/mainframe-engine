---
summary: >-
  Texture streaming phase 1 (#264, ADR 0302): CPU texel-density mip requests for StandardMaterial3D textures and terrain
  layers (per-chunk layer masks), worked out in MeshRenderer.Prepare while the dev overlay's new Textures panel is open;
  the panel shows resident MiB against what streaming would keep. Nothing streams yet.
---

# 2026-12-15: Texture mip requests (texture streaming phase 1)

Branch `claude/texture-streaming-fd78bb` (cut from the proposal PR #268). Plan:
[2026-12-15-texture-mip-requests](../plans/2026-12-15-texture-mip-requests.md).

## What changed

- `Rendering/Streaming/TextureMipRequest` (maths: metres per UV, texels and pixels per metre, level, lookahead, tail,
  bytes per level share) and `CameraSpeedTracker`; `TextureReport` (the panel's snapshot).
- `MeshGpu.MetresPerUv` per surface (computed at upload, shared by skinned views); `TextureGpu.RequestedLevel` /
  `RequestFrame` / `DisplayName`; `TerrainSplatGpu.LayerRequests` / `LayerRequestFrames`.
- `MeshRenderer.TextureRequests.cs`: the per-node request after culling (one call in `Prepare`), terrain layers from
  `TerrainData.ChunkLayerMask`, `CollectTextureReport`.
- `TerrainData.ChunkLayerMask`: lazy per chunk, marked stale by every splat write (`Commit`).
- `RenderServer.TextureRequests` (internal), main-camera lookahead, `CollectTextureReport`.
- Dev overlay `textures` panel (`DevOverlayTextures`), collapsed; it turns requests on while shown and expanded.
- Docs: `docs/design/texture-streaming.md` (the shipped part, Changes from the proposal), the proposal keeps phases 2–4;
  ADR 0302; dev-overlay, terrain, rendering-features (the splat set is 14 images and 12 samplers, as the test asserts);
  README and landing page; AGENTS.md.

## Decisions

- Proposal open questions taken with their recommendations: phase 1 ships alone (2); lookahead 0.5 s and the 2 s window
  are constants (7, the window as 120 frames). The others belong to phases 2–4.
- Requests only while the panel looks: phase 1 has no other consumer (ADR 0302).

## Dead ends

- The scene's first terrain (256 m, 64 m chunks) still allocated after 60 warmup frames with requests and the overlay
  off: terrain settling, not this change. Smaller terrain plus the terrain gates' 150-frame warmup.

## Verified

- `just build`, Release `-warnaserror -p:CompileShaders=false`, `just format-check`, `just shaders-check`, `just workflow-check`: pass.
- `just test`: 4009 passed, 5 skipped. `just test-render` (moltenvk, Apple M5): 259/259, goldens unchanged.
- `TextureRequestTests`: scene checks pass; 0 B over 240 frames with the Textures panel open (150 warmup, as the terrain
  gates: a 256 m terrain still settled past 60 frames, 0 B after 120).

## Not verified

- No Walkaway numbers: the panel is for the game to read on the M5.

## State changes

- `docs/milestones.md`: none (the proposal has no milestone row; the owner places it).
- `current-state.md`: texture streaming phase 1 shipped (ADR 0302); phases 2–4 wait on #263's KTX2 loader.

## Next

- Phase 2 (streaming `Texture2D`) from the block-compression branch (#263) once its KTX2 loader lands.

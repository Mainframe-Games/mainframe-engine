# Proposal: TAA resolve in compute

**Status:** dropped (2026-12-20). Phase 1 was built and measured: the compute resolve saved about 0.1 ms at 1×
(within the noise) and 0.5 ms at 2×, far from the 0.9 ms goal, so the owner kept the fragment resolve. Why is in
[Outcome](#outcome) and the log `memory/logs/2026-12-20-taa-compute-resolve.md`.
**Milestone:** none (G21 Speed's spirit: [speed-and-image-quality.md](speed-and-image-quality.md))

## Problem

The TAA resolve costs about 1.6 ms at 2560 × 1440 on an M5 (the Demo's Basic 3D scene, GPU zone `taa resolve`), out
of about 1.7 ms for the whole effect. A game at 60 fps has 16.7 ms; TAA alone takes a tenth of it.

Stubbing parts of `Post/Taa.vk.frag.slang` out, one at a time, shows where the time goes (medians of 300 frames,
noise about ±0.15 ms):

| Variant | Resolve (ms) |
|---|---|
| As shipped | 1.56–1.71 |
| Only the centre of the 3 × 3 neighbourhood | 0.70 |
| The 3 × 3 kept, no per-sample maths (weights, YCoCg) | 1.34 |
| No disocclusion search | 1.54 |
| No temporal moments | 1.53 |
| Bilinear history instead of the 5-tap cubic | 1.49 |
| No depth loads | 1.48 |

The resolve is bound by its nine RGBA16F scene-colour fetches per pixel: about 0.9 ms of the 1.6. Neighbouring pixels
fetch the same texels; a fragment shader cannot share them.

The opt-in supersampled history ([ADR 0304](../../../memory/decisions/0304-taa-supersampled-history.md)) pays this
four times over (+10.8 ms at 1440p), which is why it is off by default.

## Goals

- The resolve at most 0.9 ms at 2560 × 1440 on the M5 (Demo Basic 3D, the `taa resolve` zone), with the same image:
  no golden changes.
- TAAU (render scale 0.25–1, ADR 0174) and the supersampled history (ADR 0304) keep working through the same path.
- The engine's first compute post effect: storage-image post targets and a compute dispatch inside the post stack,
  reusable by later effects (SSAO, fog, clouds).

## Non-goals

- Changing the TAA algorithm. The maths stays as shipped; only where the inputs come from changes.
- A cheaper neighbourhood (Unreal's 5-tap cross at low quality). It changes the image; a quality setting can add it
  later.
- An R11G11B10 history (Unreal's). The history's alpha holds the view depth for the disocclusion test; packing it
  elsewhere is its own change.
- Writing the scene colour straight from the compute pass, which would drop the 0.12 ms `taa copy`. Later, once
  compute post works.
- Keeping the fragment resolve as a fallback. Vulkan requires storage-image support for `R16G16B16A16_SFLOAT`, so every
  device that runs the engine can run the compute path.
- Porting other post effects to compute.

## Design

**From a caller's view nothing changes.** `AntiAliasing.Taa`, the `rendering.taaSupersampledHistory` setting, TAAU and
every TAA constant behave as before. The GPU zones `taa translucent depth`, `taa resolve` and `taa copy` stay.

**The shader.** `Post/Taa.vk.comp.slang` replaces `Taa.vk.frag.slang`, with the same push block (`TaaParams`) and
bindings, plus the two history outputs as storage images (`RWTexture2D<float4>`, `rgba16f`). Groups are 8 × 8 threads,
one per history pixel. Each group first loads the scene-colour and depth texels its tile needs into `groupshared`
memory: the input region under the tile plus one texel on each side, at most 10 × 10 (the input is never denser than
the history: render scale ≤ 1, and the supersampled history is sparser still). It converts each texel once (Karis
weight, YCoCg) as it stores it. After a barrier each thread runs today's resolve, reading the 3 × 3 neighbourhood from
the tile instead of the texture. The history fetch (5-tap cubic), the disocclusion search over last frame's history and
the moments read stay texture reads: they land where last frame's pixel was, not inside the tile. Threads past the
right or bottom edge load their share of the tile and then write nothing.

This is the shape of Unreal's TAA compute shaders (`TAAStandalone.usf`, `TSRUpdateHistory.usf`) and FSR 2's
accumulate pass. On Apple GPUs threadgroup memory is tile memory, which is where the saving comes from.

**Post targets with storage usage.** `PostTargetDesc` gets `Storage` (default false). A storage target's attachments
add `ImageUsageFlags.StorageBit`. The TAA history pair sets it. The images keep `ShaderReadOnlyOptimal` between passes;
the effect moves the current target to `General` before the dispatch and back after it, with the barriers the
fragment pass now gets from its render pass. The first-frame clear of an unwritten previous target is unchanged (it is
still a colour attachment).

**The dispatch.** `TaaEffect` builds a compute pipeline through `IVulkanContext.Pipelines` (as `ComputeKernel` does;
`ComputeKernel` itself only knows storage buffers and stays as it is) with a set of five sampled images and two
storage images, one set per history target as today. It dispatches `ceil(width / 8) × ceil(height / 8)` groups over
the history, then `CopyToOutputColor` reads the result as now.

**The supersampled history after this.** At 2× the input region under an 8 × 8 history tile is at most 6 × 6 texels,
so most of ADR 0304's extra cost (four resolves per output pixel, each with nine fetches) goes. Phase 2 measures it
again; whether it then becomes the default is the owner's call, not this proposal's.

## Scenarios

- Given TAA on at native resolution, when a still or moving scene resolves through the compute pass, then every TAA
  golden is unchanged. Test: the existing `TaaTests` goldens (`taa-edges`, `taa-foliage`, `taa-ghost`,
  `taa-ghost-glass`, `taa-flicker`, `spatial-shaders-taa`, `forest-mini`).
- Given TAAU at a render scale of 0.75, when it resolves, then it matches its goldens and its sharpness thresholds.
  Test: `TaauTests`.
- Given `rendering.taaSupersampledHistory` on, when the camera drifts, then moving edges stay within 1.3 × the still
  error. Test: `ASlowlyMovingCameraStaysSharp`.
- Given a view whose size is not a multiple of 8 (a 321 × 241 window), when TAA resolves, then the last column and row are
  no further from the supersampled reference than the interior is, and nothing past the edge is written (no
  validation errors). Test: `AnOddSizedViewResolvesItsEdgePixels` (new).
- Given a resize or a camera cut, when the next frame resolves, then the history resets as today. Tests: the existing
  history-reset render tests and `TaaEffect` unit tests.
- Given TAA turned off and on again, when the effect is recreated, then the storage targets and pipeline are created
  once and disposed with the effect. Test: the allocation and validation gates of `just test-render`.

## Testing

- `just test-render`: all goldens unchanged (any change inspected), the validation gate (no barrier or layout
  warnings) and the allocation gate (the dispatch allocates nothing per frame), on MoltenVK locally and lavapipe in CI.
- Cost: the `taa resolve` GPU zone on the Demo's Basic 3D at 2560 × 1440, 300 frames, before and after, on the M5. The
  number goes into `docs/design/post-processing.md` and the log. There is no GPU-time gate in CI; this check is
  manual.

## Human checklist

- [ ] The Demo with TAA looks the same as before on the Retina display and the external monitor (no shimmer, no tile
  seams at 8-pixel steps).
- [ ] The `taa resolve` zone is at most 0.9 ms at 2560 × 1440 on the M5.

## Task list

- [ ] Phase 1: `PostTargetDesc.Storage`, `Taa.vk.comp.slang` with the groupshared tile, `TaaEffect` on the compute
  dispatch, `Taa.vk.frag.slang` deleted, `just shaders`. Done when every TAA and TAAU golden is unchanged and the
  resolve meets the 0.9 ms goal.
- [ ] Phase 2: `AnOddSizedViewResolvesItsEdgePixels`; the supersampled history's cost measured again and reported to
  the owner; `post-processing.md` (the resolve section and its cost), an ADR, the log.

## Open questions

- If the 2× history drops to an affordable cost, should it become the default? Owner, after phase 2's numbers.
- Should a 16 × 8 group beat 8 × 8 on the M5 (less halo per pixel)? Measured in phase 1; the faster one ships.

## Related

- [ADR 0166](../../../memory/decisions/0166-taa.md) TAA, [ADR 0174](../../../memory/decisions/0174-taa-upscaling.md) TAAU,
  [ADR 0304](../../../memory/decisions/0304-taa-supersampled-history.md) supersampled history.
- [post-processing.md](../post-processing.md), [gpu-resources.md](../gpu-resources.md).
- Unreal: `Engine/Shaders/Private/TemporalAA/TAAStandalone.usf`; AMD FSR 2: `ffx_fsr2_accumulate.h`.

## Outcome

Phase 1 was built (`Taa.vk.comp.slang`, storage-image history targets, the dispatch in `TaaEffect`) and its output
matched: the 22 TAA and TAAU render tests passed unchanged. It was then reverted. The whole `taa` GPU zone, Demo Basic
3D at 2560 × 1440 on the M5, three runs each alternated with a baseline from the same commit:

| | Fragment | Compute |
|---|---|---|
| 1× history | 1.55–1.75 ms | 1.41–1.71 ms |
| 2× history | 6.63 ms | 6.13 ms |

Where the compute resolve's ~1.4 ms went (stub variants):

| Part | Cost |
|---|---|
| The dispatch and two RGBA16F storage writes per pixel | 0.23 ms |
| Each group's tile load into groupshared memory | 0.21 ms |
| The 3 × 3 neighbourhood from groupshared memory, against one sample | 0.38 ms |
| The history path (5-tap cubic, moments, velocity, clip, blend) | about 0.6 ms |
| The disocclusion search | about 0 |

Groupshared memory did what it promised: the neighbourhood went from 0.86 to 0.38 ms. The compute pass then paid about
0.4 ms the fragment pass does not: the tile load and storage writes, slower than render-target writes on this GPU. The
rest of the cost is spread over the shader, so about 1.4 ms is close to this algorithm's floor here. The problem
section's premise, that the nine scene-colour reads were most of the cost, was half right: they were 0.86 ms, but
removing them costs nearly as much as it saves.

What could still lower it, untried: half-precision maths (needs the 16-bit float device feature; may change the image),
an R11G11B10 history, and 16 × 16 groups (only the 0.21 ms tile load).

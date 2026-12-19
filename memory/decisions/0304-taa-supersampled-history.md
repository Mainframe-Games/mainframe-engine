# ADR 0304 — TAA can keep its history at twice the output resolution (opt-in)

- **Date:** 2026-12-19
- **Status:** accepted
- **Docs:** docs/design/post-processing.md (TAA: supersampled history), docs/design/project-and-gamehost.md,
  memory/plans/2026-12-19-taa-supersampled-history.md

## Context

The owner saw a faint trail behind every object while the Demo's camera orbited. It is resampling blur: each frame TAA
fetches its history between texels, each fetch blurs it, and under slow motion the blur builds up. A lower feedback
where the fetch falls between texels plus a sharper cubic (`fix/taa-motion-softness`) took moving edges from 2.2× to
1.6× the still camera's error against a 4× supersampled frame. Unreal's fix at the root is a history at a higher
resolution than the screen (`r.TemporalAA.HistoryScreenPercentage` up to 200; TSR's `r.TSR.History.ScreenPercentage`).
The owner first chose it on by default, then saw what it costs.

## Decision

- **`rendering.taaSupersampledHistory`, off by default** (the owner's choice once measured):
  - `EngineOptions` / `IVulkanContext.TaaSupersampledHistory`.
  - The history pair is twice the output on each side.
  - The resolve reconstructs each history texel and keeps the variance box.
  - Its disocclusion search steps two texels.
  - The copy into the scene colour averages each 2 × 2 block.
- **Read once, when TAA first runs.** There is no live switch.

## Ruled out

- **On by default.** On the owner's M5 it made TAA's GPU time about four times longer: 1.6 → 6.6 ms at 2560 × 1440,
  and 0.48 → 1.66 ms at 1280 × 720 (the first 1440p reading, 4.5 → 15.3 ms, was a noisy run; re-measured 2026-12-20). It also takes four times the history's memory, about 470 MB at 1440p.
- **A 32-sample jitter cycle with the 2× history.** It was sharper under a still camera but flickered: 181 pixels in
  `taa-flicker`, limit 76.
- **TAAU's min/max box and a wider filter at 2×.** Neither changed the flicker; the wider filter was softer.

## Consequences

- With the setting on, moving edges are 1.2× the still error. In the Demo orbit the band 2–3 px from edges goes
  0.60 → 0.36.
- By default nothing changes; the 1× fixes stay the default.
- The base TAA cost (about 1.6 ms at 1440p) was looked at next: a compute resolve saved about 0.1 ms and was dropped
  (`docs/design/future/taa-compute-resolve.md`).

## Revisit when

- The resolve gets cheap enough (a compute resolve writing 2 × 2 texels per thread, less bandwidth) that 2× costs
  well under a millisecond at 1440p: then consider it on by default.
- A settings menu needs to switch it live: rebuild at device idle, as the render scale does.

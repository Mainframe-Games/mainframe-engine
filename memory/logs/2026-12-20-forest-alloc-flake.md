---
summary: >-
  PR #316's CI failed once on FlyingThroughAFoliageQualityForestAllocatesNothingPerFrame (lavapipe): 120 B in frame
  114, a 329.7 ms frame. It did not reproduce in 26 local runs (MoltenVK, lavapipe idle, under full CPU load, with cold
  caches, with forced stalls and SDL events). The allocation gates now name the profiler scopes that allocated, so the
  next CI failure says where.
---

# 2026-12-20: forest allocation gate flake

Branch `fix/taa-glass-motion` (PR #316). No plan (test tooling).

## What changed

- The render-test host records every `--alloc` run with the profiler and `ProfilerOptions.TrackAllocations`. A frame
  that allocates in the window gets its allocating scopes, innermost first, in the test output after the frame's
  bytes and time (`AllocatingScopes`, `RenderTestGame`). The report's own bytes are left out of the window.
- `docs/design/testing.md` (the allocation gate row).

## Dead ends

- Not the branch's code: the same gate passed in shard 1 of the previous run with identical C#, and the only changes
  since were a shader and goldens. The new TAA GPU zones are structs over fixed storage, labels are unmanaged.
- 120 B = a 24-byte header + 4 x 24 B, the shape of a list of 24-byte structs taking its first capacity (the
  2026-11-04 UI arena flake was the same kind). Nothing found by reading.
- Reproducing: 8 runs on MoltenVK, 4 on lavapipe in Docker, 10 on lavapipe with a busy loop on every core, 4 on lavapipe
  with the pipeline cache and tree bakes deleted first: all 0 B.
- A forced 330 ms stall at frames 100, 114 and 150 (5 catch-up physics steps): 0 B. So the slow frame is more likely the
  allocation's cost or companion than its cause.
- SDL events: Silk's `SdlView.OnEventReceived` boxes an enumerator for a frame with events, but the engine already
  replaces that handler (`SdlEventBatch`, ADR 0139); a pushed user event at three frames allocated nothing.
- The CI host log shows nothing unusual around the frame (no swapchain recreation, no warnings).

## Verified

- An allocation injected at frame 100 is reported as `frame 100: 88 B ... [profiler frame 100: OnUpdate 88 B; Update
  88 B; Frame 88 B;]`, with the count unchanged by the report.
- `just test-render` with every `--alloc` gate recording.

## State changes

None.

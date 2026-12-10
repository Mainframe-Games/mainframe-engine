---
summary: >-
  EngineOptions.RenderOnDemand: the loop blocks on SDL events until Tree.Frames asks for a frame (any thread), the UI
  asks for its own; a minimised window now blocks instead of spinning a core (0.98 → 0.04–0.10 s CPU per s).
---

# 2026-12-10: Render on demand

Branch `feature/render-on-demand`. Plan: [Render on demand](../plans/2026-12-10-render-on-demand.md).

## What changed

- `EngineOptions.RenderOnDemand` (off by default) and `SceneTree.Frames` (`FrameRequests`): `Request()`,
  `RequestFor(duration)`, `RequestIn(delay)`, `OnDemand`; thread-safe, allocation-free. While on demand and nothing is
  due, `Engine.OnRender` ends in `SDL_WaitEventTimeout(NULL, ms)`; a request from another thread wakes it with one
  coalesced `SDL_PushEvent`. Every SDL event, a skipped frame, a loading scene, the recorder and the profiler while
  recording produce frames.
- Time waited with no deadline is subtracted from the next update's delta (idle is a pause); time waited toward a
  scheduled frame counts.
- `UiServer.NextUpdateDelay` (RmlUi's `GetNextUpdateDelay` over the updated contexts) becomes a `RequestIn` each frame;
  `UiServer.RequestFrame` (set by the engine) and `UiHotReload.Changed`/`HasPending` wake the loop on hot reload.
- The minimised path no longer sets Silk's `IsEventDriven` (Silk 2.23 then polls `SDL_PollEvent` without sleeping) and
  blocks in the same wait.
- Render host: `--render-on-demand <frame>`; the `--minimize` script checks the process CPU while minimised.
- Docs: `engine-lifecycle.md` (Minimise corrected, new Render on demand section from the proposal, with "Changes from
  the proposal"), `game-ui.md`.

## Decisions

- Owner, at start: idle pauses game time (no catch-up); the engine schedules the UI's frames from RmlUi; the minimised
  spin is fixed in this PR.
- The API lives on `SceneTree` (`Tree.Frames`) so nodes and `Engine` subclasses reach it the same way.
- Every SDL event wakes a frame (no filtering by type): simplest correct rule; mouse motion over the window renders.

## Dead ends

- A first UI test changed `opacity` with an inline `SetProperty`: RmlUi starts transitions only on class and
  pseudo-class changes, so the test toggles a class.

## Verified

- `just build`, the Release `-warnaserror` build, `just test` (3979 passed), `just test-render` (253 passed),
  `just format-check`, `just shaders-check`, `just workflow-check`.
- `FrameRequestsTests` (13), `UiServerTests.NextUpdateDelayFollowsRmlUi`.
- `RenderOnDemandIdlesAndWakes`: 0 frames and 0.01 s CPU in the idle second; worker requests rendered in 0.1–3 ms.
- `MinimiseAndRestoreIsCleanAndResumesRendering`: 0.04–0.10 s CPU per second minimised; with the old `IsEventDriven`
  path restored temporarily, 0.98 s (the new check failed it).

## Not verified

- A minimised Demo measured by hand: the numbers above come from the render host (lit-shapes scene), same engine path.
- Windows and Linux: CI runs the render tests on lavapipe (Xvfb cannot minimise, so only the on-demand test bites).

## State changes

None.

## Next

- Owner releases the engine; then the harness bumps `MainframeEngineVersion`, sets `RenderOnDemand`, requests frames
  from every source of change and reports idle CPU before/after.

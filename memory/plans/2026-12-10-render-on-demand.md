# Plan: Render on demand

**Status:** done, see [log](../logs/2026-12-10-render-on-demand.md)
**Docs:** proposal accepted 2026-12-10, moved into [engine lifecycle § Render on demand](../../docs/design/engine-lifecycle.md#render-on-demand),
[game UI](../../docs/design/game-ui.md)
**Started:** 2026-12-10

## Goal

`EngineOptions.RenderOnDemand = true` makes the engine block on SDL events while nothing asked for a frame, with
`Tree.Frames.Request/RequestFor/RequestIn` callable from any thread to wake it; the UI asks for its own frames; a
minimised window blocks instead of spinning. Games that do not opt in behave as before.

## Not in scope

- The harness changes (part two: after the owner releases the engine).
- A `project.mfproj` setting or `GameHost` flag.
- Partial redraws; ticking nodes, timers or audio-driven signals while idle.

## Steps

- [x] `MainframeEngine/Src/Scene/FrameRequests.cs` on `SceneTree.Frames`: thread-safe requests, coalesced wake, the
      due/timeout decision and the discarded-wait delta rule, clock injected. Verified by: the proposal's
      `FrameRequestsTests` scenarios pass in `just test`.
- [x] `Engine`: the wait at the end of `OnRender` (`SDL_WaitEventTimeout(NULL, ms)`), the `SDL_PushEvent` wake, the delta
      correction in `OnUpdate`, the engine's own due sources (loading, skipped frame, recorder, profiler recording),
      `EngineOptions.RenderOnDemand`. Verified by: the render-host test below.
- [x] Minimised path on the same wait (no `IsEventDriven`). Verified by: `MinimiseAndRestoreIsCleanAndResumesRendering`
      passes with a CPU-time check, and a minimised Demo's CPU measured before/after.
- [x] `UiServer.NextUpdateDelay` (min over visible layers, panels, debugger) fed to `RequestIn`; hot reload wakes the
      loop. Verified by: `UiServerTests.NextUpdateDelayFollowsRmlUi`.
- [x] Render host `--render-on-demand` and `RenderOnDemandIdlesAndWakes`: idle renders nothing for ~1 s, a worker
      `Request()` renders within 100 ms, validation clean. Verified by: `just test-render`.
- [x] Docs: `engine-lifecycle.md` (the frame, Minimise, Render on demand: the proposal's content moved in with "Changes
      from the proposal"), `game-ui.md`; proposal status built. Verified by: `just workflow-check`, docs read back.
- [x] Gates (`.agents/workflow.md#gates`), log, PR. Verified by: each gate's output.

## Done when

- `FrameRequestsTests`, `UiServerTests.NextUpdateDelayFollowsRmlUi` and `RenderOnDemandIdlesAndWakes` pass.
- Every existing render test and golden passes unchanged; the allocation and validation gates are clean.
- The PR reports a minimised Demo's CPU before and after.
- All gates in `.agents/workflow.md` pass and a PR is open; `publish.yml` was not run.

## Open questions

- None.

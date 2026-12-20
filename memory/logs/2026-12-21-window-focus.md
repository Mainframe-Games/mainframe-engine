---
summary: >-
  Issue #314: games know whether their window has focus (Input.IsWindowFocused, SceneTree.WindowFocusChanged); losing
  focus releases held input and frees a captured cursor until focus returns; IWindowControl.GrabFocus/RequestAttention,
  and GameHost asks for focus once at launch, so a game started from a background shell no longer traps the cursor.
---

# 2026-12-21: Window focus for games

Branch `feature/window-focus`. Small: no plan.

## What changed

- `InputState.IsWindowFocused` (+ static `Input.IsWindowFocused`), `SceneTree.WindowFocusChanged` and the internal
  `NotifyWindowFocusChanged`, fed by the engine from SDL's window flags at load and `IWindow.FocusChanged` after.
- Focus loss calls `InputState.ReleaseAll` (it existed for this and had no caller) and applies `Visible` while
  `MouseMode` stays `Captured` (`InputState.AppliedMouseMode`); focus-in re-applies capture. `InputRouter` reports no
  relative motion while capture is suspended.
- `IWindowControl.GrabFocus()` (`SDL_RaiseWindow`) and `RequestAttention()` (`SDL_FlashWindow`); `GameHost` grabs focus
  on its first update when unfocused, not for `--hidden` or `--max-frames` runs.
- Tests: `InputMapTests` focus case, `GameHostTests` start-grab rule. Docs: cameras-and-input (Window focus),
  project-and-gamehost (Focus).

## Why there

The issue proposed dropping `MouseMode` to `Visible` and restoring capture on the next click. Godot's source
(`godot_window_delegate.mm`, `display_server_windows.cpp`) keeps `mouse_mode` at `CAPTURED`, releases pressed events on
focus-out and re-applies the mode on focus-in, and Unreal's permanent capture also comes back on focus. On macOS the
click that activates a window is not delivered to an SDL app (`SDL_HINT_MOUSE_FOCUS_CLICKTHROUGH` off), so restoring on
a click would need two clicks; and a game that set `Captured` in `OnReady` before its first focus event (macOS
activates a launched app a few frames in) would wait for a click on every normal launch. The game's request staying
`Captured` also means a game's own toggle (Escape frees, click captures) is not fighting the engine.

## Dead ends

None.

## State changes

None.

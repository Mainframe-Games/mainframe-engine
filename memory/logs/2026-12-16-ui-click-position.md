---
summary: >-
  UI clicks in the Demo sometimes did nothing. Mouse button events carried Silk's IMouse.Position (SDL_GetMouseState,
  the pointer after the frame's whole event pump) instead of the click's own position, and a release made while the
  mouse was captured left the UI thinking a game drag was still held.
---

# 2026-12-16: UI clicks land where they were made

Branch `fix/ui-click-position`. Small fix, no plan.

## What changed

- `InputRouter`: a mouse button event takes the position of the last motion event before it (what SDL stamps on the
  button event), falling back to `IMouse.Position` before the first motion and in relative (Raw/Disabled) modes.
- `UiServer.HandleMouseButton`: in Raw/Disabled cursor mode a release still clears the game's drag bit.
- `Engine.UseSdl` sets `SDL_MOUSE_FOCUS_CLICKTHROUGH`: on macOS the click that activates the window reaches the game
  too (SDL drops it by default).
- Tests: `UiClickTests` (a fake Silk mouse through the real `InputRouter`; a capture-then-release game drag);
  `UiTestTree` takes an optional `IInputContext`.

## Learned

- Silk.NET 2.23's SDL backend pumps every SDL event into a list, then dispatches them, and `SdlMouse.Position` calls
  `SDL_GetMouseState`. Anything read from `IMouse` inside an event callback is the state after the whole pump, not at
  that event. During a long frame (first-run texture compression, a scene load) a click made on a button and followed
  by a move away was hit-tested where the pointer ended up: the press missed, went to the game, and the click was lost.
- A game press followed by `MouseMode.Captured` (camera look) and a release while captured left `_gameMouseButtons`
  set: every later move skipped the UI and the next press counted as part of that drag, so the first click on any
  button did nothing.

## Still open

- Not reproduced live in the Demo: the owner saw it once and it did not recur on retry. The tests reproduce both
  mechanisms.
- Not checked by hand: the first click into an unfocused Demo window now reaching its button on macOS
  (`SDL_MOUSE_FOCUS_CLICKTHROUGH`).

## State changes

None.

# ADR 0416 — Sounds behind walls

- **Date:** 2026-12-25
- **Status:** accepted
- **Docs:** docs/audio/audio.md#sounds-behind-walls

## Context

Sounds behind walls were as clear as those in the open (#403). docs/proposals/audio-2.md#sound-occlusion has the design, from before entities; this records what differs.

## Decision

- **A component on the body, `SoundTransmission`,** says what comes through, not `PhysicsMaterial`, which only tiles have since the port to entities. Without one a body is a wall of a house.
- **The layers are a mask**, `audio.occluderLayers` in `project.mfproj` and `AudioServer.OccluderLayers`. Projects have no names for layers. The default is 0: a game says which bodies are walls, as characters and crates should not muffle.
- **A clear line to the sound is enough.** Only where the middle ray is blocked are the two beside it cast. So most emitters cost one ray, and one that stands against the wall of a corridor is not muffled by that wall.
- **What could be heard is tested too**, not only what has a voice. Otherwise a sound that a wall made inaudible would never come back when the wall is gone.
- **A one-shot is tested once, as it starts.** It is short.
- **Main thread, 32 emitters a frame.** Each waits at least 50 ms for its next turn.

## Consequences

- Sounds do not come round corners or through the door of a closed room: a wall between is a wall. Steam Audio's pathing (#404) is for that.
- It is in 3D only. In 2D a game sets the volume.

# ADR 0423 — The reverb of a place comes from the surfaces around the listener

- **Date:** 2026-12-25
- **Status:** accepted
- **Docs:** docs/audio/audio.md#the-reverb-of-a-place, docs/audio/steam-audio.md#the-reverb-of-a-place

## Context

Reverb was an effect of a bus, set by hand (ADR 0031). #404 wants one that follows the room, with Steam Audio's ray-traced reflections. Those can be worked out for each sound or for the listener alone, and from
rays through the physics or through a copy of the level.

## Decision

- **One reverb, of the place where the listener is.** All sounds in 3D go into it. Working out the rays costs as much as one source, and so does the audio thread, however many sounds play.
- **Far sounds are more of the room.** Distance takes half as many dB from what goes into the reverb as from the sound itself. Real rooms take nothing, but a sound far off is mostly in another room.
- **The surfaces are the static bodies of the physics** within 40 m, copied when something changes there or the listener has moved by a quarter of that. The game marks up nothing. What sound does on a body is a component
  beside it, `SoundReflection`, as `SoundTransmission` is.
- **The engine does everything but the acoustics:** `AudioAcoustics` gets triangles, the listener and the sounds, and gives the reverb back. The rays run on a thread of the server's, ten times a second at most, and only
  while the listener moves or the surfaces change.
- **The reverb goes to the master bus** before its effects. The volumes of a sound's own buses count for it, their effects do not.
- **It is worked out while the game runs, not baked.** One source takes 20 to 30 ms on the other thread, and what the player builds or blows up counts.

## Ruled out

- **Rays through the physics world:** it allows no query beside a step, so they would have to run on the game thread: 130,000 for each time.
- **Reflections for each sound:** eight cost as much as all else that the audio thread does, and each one more adds to the rays. It would tell a sound in a hall from one in the corridor beside it.
- **Steam Audio's parametric reverb:** a fifth of the cost, but it has no direction and no echoes, and there is only one reverb to pay for.

## Consequences

- A sound in the next room has the reverb of the listener's. Sound that comes through doorways is the next step.
- Bodies that move are not surfaces: a door of the kind has to be static while it is shut to count.

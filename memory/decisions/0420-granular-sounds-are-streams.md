# ADR 0420 — Granular sounds are streams, and their parameters move on the audio thread

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/audio/granular.md, docs/proposals/audio-2.md

## Context

[ADR 0315](0315-procedural-sound-in-the-runtime.md) brings granular textures into the runtime (#401). It left open how a game plays one, where its parameters live and what "deterministic" means for it.

## Decision

- **`GranularSound` is an `AudioStream`.** Emitters, `PlayOneShot`, buses, voice stealing and later virtual voices and occlusion work on it with no path of their own. There is no component or node that plays only granular sounds.
- **The game sends targets, the audio thread does the rest.** Seeking, curves and grains run in `GranularSource`, so a slow game frame is not heard as a step, and a change costs one command.
- **Time is counted in ticks of 64 frames from the start of the sound,** not in device blocks. The output for a seed is then the same with every block size.
- **Density does not change loudness** where grains overlap (their summed power is held). A curve for volume says what is louder; otherwise every density curve would need a second one against it.
- **Parameters are adaptive music's** (`MusicParameterSet`, and the evaluation of `MusicCurve`, now `ParameterCurve`). The Studio package can use one curve editor for both.
- **`GranularParams` holds four named values in place.** Components cannot hold arrays, and four covers every texture of the proposal's table.

## Ruled out

- **An `AudioStreamGenerator` fed by the game:** it needs a producer thread or work each frame, and runs dry when a frame is late.
- **Evaluating curves on the game thread,** as adaptive music does: its layers change volume only, whereas grains start between frames.
- **A recorded hash of the output:** the operating systems' maths libraries differ in the last bit.

## Consequences

- Recordings for grains are always decoded in memory, also large ones.
- A sound changes for the next play after `Rebuild()`, not while it plays. The Studio's editor (AU6) will need to restart its preview or gain a live path.

## Revisit when

- A sound needs more than 64 grains, 8 parameters or live edits.

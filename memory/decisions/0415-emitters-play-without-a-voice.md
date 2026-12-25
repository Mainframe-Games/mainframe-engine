# ADR 0415 — Emitters play without a voice

- **Date:** 2026-12-25
- **Status:** accepted
- **Docs:** docs/audio/audio.md#virtual-voices

## Context

An emitter that found no voice, or lost it, stopped for good, and one out of earshot kept its voice to mix silence. A streamed world has thousands of emitters and a bus some dozens of voices (#402). The design is in docs/proposals/audio-2.md#virtual-voices; this records what was decided while building it.

## Decision

- **`Playing` says that time goes on in the sound, not that it is heard.** A short sound nobody hears still counts as playing until it would have ended, so what a game does after a sound does not depend on the listener or on the volume settings. The proposal ended such sounds at once.
- **An emitter without a voice keeps its position by the clock of frames.** A voice that is taken away hands its position over from the audio thread.
- **A bus has up to 8 slots more than voices.** What gives way fades out over 20 ms in a slot of its own while the other sound starts, so nothing clicks. When all of them still fade, a sound that goes on waits for a frame or two.
- **A new sound beats an older one that is as loud; one that goes on has to be 3 dB louder.** The last shot of many is heard, and loops do not take turns.
- **No public `AudioServer.Submit` (#400).** The server reads the emitters itself since ADR 0338, so nothing outside it has voices to update.
- **No warm state.** A streamed sound is decoded once it has a voice, and its fade in waits for the first samples. As most sounds get their voice at the edge of hearing, those few milliseconds are not noticed. Decoding ahead would need stream channels without voices.
- **One thread.** 10,000 emitters that all play take 0.2 ms in a cloud container; those far from a voice are looked at every fourth frame.

## Consequences

- `AudioServerStats.Rejected` counts sounds that were not heard at all, and `Steals` those that gave their voice to another.
- `PlayOneShot` has a voice or none, as before: it gives back a handle to it.
- The default SFX bus has 64 voices instead of 32.

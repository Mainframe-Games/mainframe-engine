# ADR 0338 — Audio emitters are gathered by the audio server, and a countdown times out for one step

- **Date:** 2026-12-23
- **Status:** accepted
- **Docs:** docs/audio/audio.md, docs/engine/ecs.md, docs/proposals/ecs-migration.md

## Context

Issue #370 wants sounds and timers in entities. A voice belongs to a node that the `AudioServer` asks for its place each frame, and that hears
of its end. A timer tells through a signal. Components hold neither references nor events, and all calls to the mixer stay in `AudioServer`.

## Decision

- **`AudioEmitter3D` and `AudioEmitter2D` say what is to be heard; the server makes it so.** Once a frame, before it goes through its
  voices, it goes through the emitters: it starts what is to play and does not, places what plays, and stops what no longer should or has no entity.
- **`Playing` is both the wish and the answer.** The game sets and clears it, and the server clears it when the sound ends or loses its voice. A game
  that asks "is it still playing" and one that waits for the end read the same field.
- **Only a sound that is heard has an object**, the owner of its voice, from a pool. There are never more than voices, however many emitters there are.
- **One place for the maths.** `VoiceSpace` has the nodes' attenuation, pan, low-pass and doppler, and both use it.
- **`AudioBusName`** is a bus in a component: a number for a string, as `ResourceHandle<T>` is for a resource.
- **`Countdown` has `TimedOut` for one step** in place of the signal, as a path follower has its event. A system that runs once a step sees
  each timeout once, in any order. It is not called `Timer`, which is the node, and the threading type.

## Alternatives

- **A system in `Update` that calls the server.** Starting a voice is main-thread work, and the listener is only known when the server's frame begins.
- **Commands that record "play this".** They fit `PlayOneShot`, which any code can already call. They do not move with an entity.
- **Entities with a finished tag.** Adding and removing one moves the row twice for each timeout.

## Consequences

- An emitter that found no voice stays silent until it is played again, as a node does. Voices that come back when there is room are part of the
  audio plan (virtual voices).
- The listener stays a node until cameras are entities.

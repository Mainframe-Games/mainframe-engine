# ADR 0356 — An animator plays the clip its component names

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/animation/entities.md#clips

## Context

After [ADR 0355](0355-skeletons-of-entities.md) entities had bones that only code could move. `AnimationPlayer` has the clips, crossfades, events and root motion, but as a node with signals, a queue and calls such as `Play()`.

## Decision

- **`Animator` states what should play.** A system writes `Clip`; when the name differs from what plays, that clip starts. Systems that choose from the state of the character can write the same name every frame. `Restart` is for the rest.
- **The clip code is shared.** `ClipClock` (time, loops, events passed), `PoseMixer` (sampling and crossfade into a `SkeletonPose`) and `RootMotionTracks` were taken out of `AnimationPlayer`, which uses them too. So both give the same bones, which a test compares.
- **What starts is prepared on the calling thread; playing on is a job.** Binding a clip to bones allocates and is rare. The step of an animator touches only its own pose and targets.
- **It runs before `PostUpdate`**, not as a system in it: IK and look-at systems then have an order without naming the engine's. Animators with `FixedStep` run before `FixedUpdate`, so a character controller reads the root motion of the same step.
- **Events and ends are world events**, sent after the jobs in the order of the entities, so a run is the same on any number of workers.
- **Tracks without a bone need an `AnimationTarget`** on what they move. An entity has no path to find it by.
- **Value, bezier, method and audio tracks are not played.** They set properties by name through reflection. A system that reads the events does the same with types.

## Alternatives

- **A `Play` command or event**: two systems that ask in one frame would need rules; the component has the last write.
- **Clip instances as entities**: layers would come free, but each character is then several entities that change every time a clip starts.

## Consequences

- One animator moves one skeleton. A second one on it is reported and left out.
- Games with property tracks have work to do when they move to 2.0. The scene converter names each of them.

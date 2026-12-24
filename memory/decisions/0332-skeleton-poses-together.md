# ADR 0332 — Skeleton poses are worked out together, when one is read

- **Date:** 2026-12-23
- **Status:** accepted
- **Docs:** docs/animation/animation.md#clips-and-tracks, docs/proposals/ecs-migration.md

## Context

Issue #366 wants animation evaluated per character on all cores: 10,000 evaluations in 200 µs on the M5. Each `AnimationPlayer` sampled
its clips and wrote the bones inside its own update, one after the other. Games read bones right after an update and expect the new
pose, and signals, method keys and root motion happen in the order of the nodes.

## Decision

- **An update splits in two.** The playhead, events, root motion, nodes and values stay where they were. For a skeleton the player
  stores a request: the clips, their times, the weight.
- **The first read or write of a bone finishes all requests of the tree** as one job, and the end of the frame's process does so at the
  latest. Every access to the pose already went through one method of `Skeleton3D`, which now also waits.
- A request replaces a waiting one of the same clips. Any other finishes the waiting pose first, because it may move other bones.
- **The pose stays in the skeleton's arrays, and playback in the player.** Components for them come with the gameplay API (phase 6),
  over the same `SkeletonPoser`: until an entity without a node can show a skinned mesh, nothing would read them.

## Alternatives

- **Evaluate at a fixed place of the frame.** Simpler, but code that reads a bone in `OnProcess` would see the last frame's pose.
- **One entity per bone.** 50 entities a character to copy and keep in order, for data that is only used as a whole.

## Consequences

- A game that updates one character and reads its bones before the next one updates gets no parallel poses. It is not slower than before.
- Node and value tracks are still written on the main thread, since setters can run any code.

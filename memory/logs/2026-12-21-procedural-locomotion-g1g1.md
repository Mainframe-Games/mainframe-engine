---
summary: >-
  G1g.1 procedural locomotion, four stacked PRs: HumanoidRig over Node3D joints and 0 B pose writes (a), GaitStyle and
  GaitCore (b), the ProceduralLocomotion3D node and the Demo's Procedural Walk scene (c), then LocomotionRecorder, the
  checks on generated motion, mfe anim gait, rolling feet, the allocation gate, the benchmark and the procedural-walk
  render test (d). Pulled by MOTH's robots (#347).
---

# 2026-12-21: Procedural locomotion G1g.1

Branches `feature/procedural-locomotion` (a, #348), `-gait` (b, #349), `-node` (c, #350), `-tools` (d), each on the
last. Plan: [2026-12-21-procedural-locomotion-g1g1](../plans/2026-12-21-procedural-locomotion-g1g1.md). Design:
`docs/design/animation.md#procedural-locomotion-g1g`; the proposal keeps G1g.2 to G1g.4.

## What changed in phase d

- `LocomotionRecorder`: the node's output as an `Animation` (bone or node tracks, hips with root motion folded in).
  `LocomotionCheckTests`: a walk with a 45° turn and a stop passes every check on the Mixamo-named rig and on a 1.3×
  centimetre VRoid rig in A-pose.
- `mfe anim gait` (`AnimCommands.Gait.cs`): headless physics, the model on a capsule, flat or 10° slope; writes and links
  the clip and checks it. `MfeCliTests` record walk, run, sneak, limp and a slope walk on the test character.
- Feet roll on heel and ball, the heel rises at 12° of dorsiflexion, a planted foot pivots on its ball in sharp
  turns, the lift-off pitch carries over (600°/s at most), the swing's knee bend eases in, a run's flight is a projectile
  arc. Walk `TurnRate` 150°/s. `ProceduralLocomotion3D.Map` takes a humanoid map for skeletons (the `.mfmeta` one).
- `footSlide` takes the lesser of the ankle's and the toes' slide.
- `ProceduralLocomotionAllocatesNothing` (100 walkers, both rig kinds, 0 B), `ProceduralLocomotionBenchmarks` (1/100/1 000:
  12 µs, 0.54 ms, 7.5 ms with physics, 0 B; not in `baseline.json`), render test `procedural-walk` (moltenvk golden).

## Why there

The checks were the point of phase d, and they found real faults the unit tests had passed: toes under the ground,
the ankle past its range, knee spikes at lift-off. The tests' own measures (ankle-only slide, a mid-stance window) had
hidden them, so the tests now measure the way the checks do (heel, ankle and toes; the sole's side tilt at any time).

## Left

- A run's flight still draws `physics` warnings: its landing pulls the hips down hard (the foot lands far ahead). G1g.2.
- The checks' ground is flat: slopes read as flight. G1g.2's ground function.
- The lavapipe golden comes from CI (`just goldens-from-ci`).

## State changes

- milestones G1g: 🚧 (G1g.1 done: ProceduralLocomotion3D walks, runs, sneaks and limps on skeletons and node rigs; G1g.2 next)

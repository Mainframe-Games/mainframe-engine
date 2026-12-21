# Plan: Procedural locomotion G1g.1: walk, run, turn and limp on uneven ground, on skeletons and node rigs

**Status:** done (four PRs open; the lavapipe golden comes from PR 4's CI run)
**Docs:** [Procedural animation proposal](../../docs/proposals/procedural-animation.md) (approved 2026-12-21),
[Animation and skinning](../../docs/animation/animation.md), [ADR 0281](../decisions/0281-humanoid-map-and-canonical-angles.md),
[ADR 0311](../decisions/0311-ragdoll-drives-from-node-writes.md); issue #347 (MOTH's robots)
**Started:** 2026-12-21

## Goal

A `ProceduralLocomotion3D` under a `CharacterBody3D` makes a humanoid walk, run, sneak and limp with planted feet on
flat ground, ramps and bumps, turn while moving and on the spot, stop on both feet and walk to a point, at 0 B per
frame. It drives a skinned `Skeleton3D` and a rig of `Node3D` joints without ankles (MOTH's robots), and leaves the parts
outside its `WriteMask` to game code. G1g.1 of the proposal, plus its Rigs of nodes, `WriteMask` and limp.

## Not in scope

- G1g.2: steps and stairs, inertialization, lead-foot starts and two-step half turns, the upper-body clip layer,
  look-at, the checks' ground function, the job path and the level of detail.
- G1g.3 (shoves, falls, get-up) and G1g.4 (motion matching).
- Changes in MOTH itself. MOTH adopts the node after a release that has it (its own work; no MOTH repo on GitHub).

## Steps

Four phases, one PR each, in order (each builds on the last). Every phase passes the gates in `.agents/workflow.md`;
`just test-render` only in phase d (the first that renders anything new).

### Phase a: the rig (PR 1)

- [x] a1. `HumanoidRig` reads and writes through an internal joint source (count, parent, rest local and global, find,
  pose get/set, global scale, save/restore): `SkeletonJoints` (today's behaviour) and `NodeJoints`. No behaviour change
  for skeletons. Verified by: every existing `Tests/MainframeEngine.Tests/Animation/Humanoid` and `Authoring` test passes
  unchanged.
- [x] a2. 0 B `ApplyPose(HumanoidPose)` and `ReadPose(HumanoidPose into)`: scratch arrays owned by the rig, no lambdas.
  Verified by: `HumanoidRigAllocationTests.ApplyAndReadPoseAllocateNothing` (`AllocationGate.SmallestWindow`), and the
  old `ReadPose()` returns the same angles as the new overload.
- [x] a3. `HumanoidRig(Node3D jointsRoot, HumanoidNodeMap map)`: joints are the mapped nodes and their ancestors up to
  the root; rest = local transforms at construction; a leg with no `Foot` node gets a virtual end joint at
  `LegEndOffset` (lower-leg local; default the upper leg's length along hip→knee) whose writes are dropped. Required:
  hips, both upper and lower legs. Verified by: `NodeRigTests` on a MOTH-shaped `NodeRobot` built in code
  (`Tests/MainframeEngine.Tests/TestAssets/NodeRobot.cs`): proportions (leg length 0.86 m ± 1 cm), a canonical pose
  applied then read back within 0.5° per joint, a knee flex of 60° bends the `Knee` node 60° about its hinge, and a
  missing required joint throws naming it.
- [x] a4. `HumanoidMap` detection over a node hierarchy (`HumanoidMap.Detect(Node3D root, …)`: the detector's names,
  parents and positions read from `Node3D`s, keyed by path relative to the root). Verified by:
  `NodeRigTests.DetectsTheNodeRobotsLegsByStructure` (hips, upper and lower legs found on `NodeRobot`).
- [x] a5. Docs: `docs/animation/animation.md` (humanoid rigs of nodes), AGENTS.md if a file moves. PR 1.

### Phase b: the gait core (PR 2)

- [x] b1. `Src/Animation/Procedural/`: `Foot`, `GaitStyle` (`Resource`, `.mfres`; speed range, `DefaultSpeed`, stride and
  cadence over speed, duty factor, foot, pelvis, upper body, slope, limits, `Asymmetry`), built-in `walk`, `run`,
  `sneak`, `limp` under `MainframeEngine/Assets/Animation/Gaits/` (built in code instead, `GaitStyle.Create(Gait)`: no
  content path to resolve, and a game saves its own `.mfres`). Verified by: `GaitStyleTests` (round-trip through
  `ResourceSaver`/`ResourceLoader`, the built-ins load, stride × cadence = speed within 1 %).
- [x] b2. `GaitCore` (structs only, no nodes): phase, stance windows per foot with asymmetry, style blend by speed at the
  same phase, Froude scaling by leg length, landing prediction (velocity × swing time turned by the yaw rate + track
  offset), pelvis height/bob/sway/lean (atan(a / g)), spine counter-rotation, arm swing, head stabilisation, all clamped
  to `HumanoidLimits`. Verified by: `GaitCoreTests` (phase continuous across a walk→run change; duty factor < 0.5 within
  one run cycle; leg-length scaling ±5 %; landing point on a turn; lean within 2° of atan(a / g); limp stance and step
  ratios), and a 0 B check of `GaitCore.Step`.
- [x] b3. Docs: proposal task list ticks only (the design page comes with the node). PR 2.

### Phase c: the node (PR 3)

- [x] c1. `ProceduralLocomotion3D` (`Src/Scene/Nodes3D/`): `Body`, `Skeleton` or `JointsRoot` + the `Joints` NodePath
  group + `LegEndOffset`, `Styles`, `Request(string)`/`Request(Gait)`, `SetDirection`, `SetSpeed`, `TurnTo`, `MoveTo`,
  `Stop`, `AutoGait`, `DriveBody`, `Enabled`, `Weight`, `WriteMask`, `HurtLeg`, read-outs, `ProcessPriority` 900,
  configuration warnings. Verified by: `UnmappedRigWarnsAndDoesNothing` (skeleton and node rig).
- [x] c2. Foot planting: stance feet world-locked, swing arcs, one downward probe per step at lift-off (+ mid-swing
  re-probe on a direction change) through `DirectSpaceState`, catch-up steps out of reach, pelvis from the feet, leg IK
  with `TwoBoneIk.SolveMid` (knees forward), foot pitch to the ground normal where a foot joint exists, masked 0 B
  writes. Signals `FootPlanted`, `GaitChanged`, `Stopped`, `Arrived`. Verified by (headless physics, fixed step):
  `GaitFollowsBodySpeed`, `FeetPlantOnSlopeAndBumps`, `TurnWhileWalkingLeansIntoTheTurn`, `TurnOnTheSpotKeepsAFootDown`,
  `StopEndsOnBothFeet`, `FootPlantedFiresOncePerStep`, `MoveToArrivesAndStops`, `WalkToRunKeepsPhaseAndHasNoSpike`
  (spike measured from the written bones), `RobotOfNodesWalksWithFeetPlanted`, `WriteMaskLeavesTheRestToTheGame`,
  `LimpFavoursTheHurtLeg`. Built: the leg solve is analytic in the node (law of cosines, knee towards the foot's
  forward) rather than `TwoBoneIk.SolveMid`, and a planted foot out of reach is dragged in rather than given a
  catch-up step (`shortcut:` in the code).
- [x] c3. Docs: `docs/animation/animation.md` section for the node (API, frame order, node rigs). PR 3.

### Phase d: recording, gates, showcase (PR 4)

- [x] d1. `LocomotionRecorder` (bone tracks for skeletons, node tracks for node rigs; hips with the body's motion
  folded in) and the `TallCharacter` test rig (1.3×, A-pose, VRM names; committed with a generator check). Verified by:
  `ProceduralWalkOnFlatGroundPassesChecks`, `OneStyleFitsTwoRigs` (`AnimationChecks`, Motion root, no findings).
  Built: the tall rig is `SyntheticHumanoid` (VRoid, A-pose, bone frames, centimetres scaled to 1.3×), not a committed
  asset; the walk has a 45° turn and a stop. Fixing what the checks found: rolling feet, heel rise, ball pivot,
  lift-off continuity (docs/animation/animation.md#feet-on-the-ground).
- [x] d2. `mfe anim gait <model> --style --speed --seconds --terrain flat|slope -o <library>`. Verified by: a CLI test
  that records a clip and `mfe anim check` passes on it; contact sheets for walk, run, sneak, limp rendered with
  `mfe anim render` and attached to the PR. Built: `GaitRecordsAProceduralWalkThatPassesTheChecks` (walk, run, sneak,
  limp, slope walk); a run's flight and a slope draw `physics` warnings the test allows.
- [x] d3. Gates: `ProceduralLocomotionAllocatesNothing` (100 characters, skeleton and node rigs, walking, turning,
  stopping, 600 frames, 0 B after warm-up); `ProceduralLocomotionBenchmarks` (1, 100, 1 000 characters) added to
  `baseline.json` only on the quiet Mac. Verified by: the gate test passes; `just bench-allocations` passes. Built: the
  benchmark ran allocations-only (0 B at all three sizes); not added to `baseline.json` (not a quiet machine).
- [x] d4. Render test `procedural-walk` (skinned character and node robot mid-stride on flat ground and the ramp,
  shadows on, self-check that planted soles touch the surface), goldens `moltenvk` (local) and `lavapipe` (from CI with
  `just goldens-from-ci`). Verified by: `just test-render-filter ProceduralWalk`, PNGs inspected.
- [x] d5. Demo scene `procedural_locomotion` (skinned walker, box robot of nodes, a limper, one following the mouse
  with `MoveTo`, ramp and bumps); `just demo-screenshots`. Verified by: the Demo's scene tests and its screenshot.
  Moved into PR 3 at the owner's ask (to see it). Built with routes walked by `MoveTo` (walker with stops, limper,
  runner, robot) instead of a mouse follower, so the screenshot is stable.
- [x] d6. Docs: move the shipped G1g.1 part of the proposal into `docs/animation/animation.md` with "Changes from the
  proposal", landing page and README features, AGENTS.md project structure (no log: the workflow writes none since #351). State changes in the
  PR: G1g row 🚧 G1g.1 done. PR 4.

## Done when

- The 14 G1g.1 scenarios of the proposal (with the three node-rig and limp ones) exist as unit tests with those names
  and pass.
- `ProceduralLocomotionAllocatesNothing` passes, and `procedural-walk` passes on `moltenvk` and `lavapipe`.
- All seven gates in `.agents/workflow.md` pass on each phase's PR.
- Four PRs are open or merged, each with a `## State changes` section; the last moves G1g to 🚧 with G1g.1 done.
- Contact sheets for `walk`, `run`, `sneak` and `limp` are attached to PR 4 for the owner's look (Human checklist).

## Open questions

- Is the leg IK's knee-forward pole enough for box knees, or does MOTH want a pole per robot? The owner, after the Demo
  scene's box robot (phase d).

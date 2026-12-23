# Plan: Procedural locomotion G1g.2: steps, stairs, starts, stops, layers and crowds

**Status:** done (phase d in PR 8)
**Docs:** [Procedural animation proposal](../../docs/proposals/procedural-animation.md) (approved 2026-12-21; G1g.2
scenarios, Threads and crowds, Each frame), [Animation and skinning › Procedural locomotion](../../docs/animation/animation.md#procedural-locomotion-g1g)
(what G1g.1 shipped), [G1g.1 plan](2026-12-21-procedural-locomotion-g1g1.md), [ADR 0293](../decisions/0293-job-system.md)
(jobs); issue #347 (MOTH's robots)
**Started:** 2026-12-21

## Goal

`ProceduralLocomotion3D` climbs kerbs and stairs and stops at a step too high (`Blocked`). It starts with the foot away
from the turn and turns 180° in two steps. Discrete switches go through an inertializer with no `spike` finding. A clip
on an `AnimationPlayer` can take the arms (or any parts) while the legs walk. The head can look at a point. The checks
measure stairs and slopes against a ground function. A 1 000-character crowd runs its gait on the job workers with a
distance level of detail, at 0 B per frame. G1g.2 of the proposal, plus the run-landing fix G1g.1 left (PR #352, Not
done).

## Not in scope

- Key poses per gait (open question 5): left until the owner's human check of the Demo finds the parameters robotic
  (owner, 2026-12-21).
- G1g.3 (shoves, staggers, falls, get-up) and G1g.4 (motion matching).
- Ladders, climbing, vaults, jumps: authored clips with root motion (G1e), not the gait.
- Changes in MOTH itself.

## Steps

Four phases, one PR each, stacked on PR #352 (`feature/procedural-locomotion-tools`) and rebased as the G1g.1 PRs
squash-merge (owner, 2026-12-21). Every phase passes the gates in `.agents/workflow.md`; `just test-render` in phases b
and d (they change renders), filtered render tests in the others.

### Phase a: switches, starts and turns (PR 5, `feature/procedural-locomotion-switches`)

- [x] a1. `Inertializer` (`Src/Animation/Procedural/`): per joint, the rotation and position offset at a switch decays
  to zero on a critically damped curve over `blendTime` (default 0.25 s); `Begin(from, to)` records offsets, `Apply`
  adds the decayed offset to the written pose; 0 B, a struct pool sized to the rig. Verified by: `InertializerTests`
  (offset halves near `blendTime`·0.3, reaches zero at `blendTime`, velocity continuous at the switch, no allocation).
  Built: Bollo's quintic per channel rather than a critically damped spring (it ends exactly at `blendTime`); the source is
  carried on by its velocity, so a no-change switch leaves no offset. Tests: decay without overshoot, velocity kept, mask
  bits, short way round, no-change switch, 0 B.
- [x] a2. The node inertializes its discrete switches: start out of idle, stop into idle, `Request` of another style,
  `Enabled` and `Weight` changes, `WriteMask` changes. Verified by: `StartLeadsWithTheFootAwayFromTheTurn` (the right
  foot steps first for a start 45° to the left; recorded clip: no `spike`), and a stop's recorded clip has no `spike`.
  Built: gait switches leave the legs and pelvis out (an offset slides planted feet); parts taken over (`Enabled` back
  on, `WriteMask` gaining parts) blend from the rig's pose, legs included; `Weight` eases over a quarter of `BlendTime`.
  Turning the node off or dropping parts from the mask hands over at once (phase c's clip layer does the way out).
  `StartLeadsWithTheFootAwayFromTheTurn` (start, walk and stop: no findings at all), `TakingPartsOverBlendsWithoutAJump`.
- [x] a3. Lead foot: a start picks the foot on the side away from the direction of travel; a `TurnTo` leads with the
  foot on the turn's side; a 180° `TurnTo` turns in two steps (not one pivot past range). Verified by:
  `HalfTurnInTwoSteps` (two steps, lead foot on the turn's side, no `range` or `flip` finding). Built: from 135°, two
  pivot steps of 90° (2.2 step durations each, under the checks' 180°/s root yaw rate), the standing foot pivoting on
  its ball; at most one settling step after. Both sides; no findings at all.
- [x] a4. Run landing: the run's landing spot moves closer under the body (landing ahead by about the hip's velocity ×
  a fraction of the stance time, Froude-scaled), so the stance does not pull the hips down. Verified by:
  `mfe anim gait --style run` has no `physics` warning and `MfeCliTests` stop allowing it for the run. Built: 80 % as
  far ahead (60 % dropped the hips before take-off), and the `physics` check counts a foot on its heel as down.
- [x] a5. Sharper turns at speed: `TurnRate` up to the style's own (walk 240°/s back from 150) with turn steps (the
  planted foot pivots on its ball, the next landing turns into the new heading). Verified by: `LocomotionCheckTests`
  walk with a 90° turn passes every check (G1g.1 kept it to 45°). Built: `TurnRate` stays 150°/s (the checks' root yaw
  rate is 180°/s); landings aim at the hips' mid-stance on the arc, a swinging foot keeps to its side, a swinging knee
  bends at most 900°/s. Both rigs pass the 90° turn.

### Phase b: ground, kerbs and stairs (PR 6, `feature/procedural-locomotion-stairs`)

- [x] b1. `AnimationCheckOptions.Ground`: an optional height function (world XZ → Y). `ground`, `footSlide` and
  `physics` measure against it; null keeps today's flat rest ground. `mfe anim gait` builds it from its course and
  stops noting slope `physics` false positives. Verified by: `AnimationChecksTests` (a clip on a ramp passes with the
  ramp's function and fails `ground` without it), `GaitRecordsAProceduralWalkThatPassesTheChecks` slope case with no
  warning allowed. Built: the function takes the clip's character-space X, Z (relative to the floor the clip starts
  on), not world; `AGroundFunctionMeasuresFeetOnARamp`. The read-back `mfe anim check` has no course, so off flat ground
  the test judges only its errors.
- [x] b2. Steps: the landing probe sees a height change. Up to `GaitStyle.StepHeight` (walk 0.35 m) the swing raises
  the foot over the edge (the swing curve's apex above the higher surface plus clearance, the foot held back until past
  the edge) and the pelvis follows the higher foot; a landing on an edge (less than 60 % of the foot on the tread)
  shortens or lengthens the step to the tread. Verified by: `StepsUpAKerb` (30 cm; the swing foot stays above the top
  until past the edge), and `ClimbsAndDescendsStairs` (17 cm risers, 28 cm treads; every planted foot ≥ 60 % on a
  tread; pelvis height changes by no more than one frame's motion; the recorded clip passes the checks with the stairs'
  ground function). Built: an engine addition, `CharacterBody3D.MaxStepHeight` with perching on edges (the capsule
  could not climb a riser; Unreal's `StepUp`, Jolt's `WalkStairs`; `Physics3DQueryTests`), which the node sets from
  `StepHeight`. Landings move onto the nearer tread (heel or toe tip 1 cm clear of the edge) and, past a step's height
  from the standing foot, back towards the body; swings go over the edge first down and up first up, clear by 3 cm plus
  the drawn toe drop; steps up or down land flat. On steep ground a speed from the step height and a leash on the planted
  feet keep the body with the feet; the hips keep their world height through the body's step and rise at most
  1.2 m/s; a planted foot ahead on a higher tread rolls onto its ball within the ankle's range. Every planted foot
  100 % on its tread, hips under 3 cm a frame (2.7), no findings.
- [x] b3. `Blocked` signal: a step higher than `StepHeight` stops the character before it on both feet and fires
  `Blocked` once. Verified by: `BlockedByAStepTooHigh`. Built: only with `DriveBody` (the node owns the speed); a
  low ray along the travel finds the riser, a chest-height ray that also hits means a wall (no `Blocked`); the body stops
  0.45 of a leg short.
- [x] b4. `mfe anim gait --terrain steps` (a flight of stairs in the course). Verified by: a `MfeCliTests` case. Built: twelve
  17/28 stairs from 2 m; the walk climbs three in its 3 s with no findings.
- [x] b5. Stairs in the Demo's Procedural Walk route and in the `procedural-walk` render test (a third character on
  stairs; self-check that planted soles touch the treads). Verified by: the render test passes with the updated
  `moltenvk` golden (inspected), `just demo-screenshots` image updated and looked at; lavapipe golden from CI. Built: a fourth Demo character walks a loop over eight
  stairs up to a landing and down (`EveryCharacterWalksItsRouteOnItsOwnFeet` checks it reaches 1.3 m); the render test's
  climber starts behind the ramp's walker, its planted soles checked heel to toe tip on their treads.

### Phase c: layers and look-at (PR 7, `feature/procedural-locomotion-layers`)

- [x] c1. Upper-body clip layer: with `Arms` (or `Spine`, `Head`) out of `WriteMask`, an `AnimationPlayer`'s clip owns
  those parts; changing `WriteMask` at run time hands the parts over through the inertializer both ways (the node adds a
  decaying offset to what the player wrote). Verified by: `UpperBodyClipOverTheGait` (a `wave` clip baked with
  `PoseBaker`: arm bones follow the clip, legs follow the gait with no `footSlide`, no `spike` in and out).
  Built: while any part is out of the mask the node reads the other writer's pose before its own write, so parts taken
  back start with the clip's velocity; parts handed back go through a second `Inertializer` whose offset sits on what
  the other writer wrote each frame. A handed-back joint nobody writes (its rotation is still the hand-off's) keeps its
  target. `MaskOf` is a table now: the `WriteMask` setter allocated `params` arrays. The 0 B gate hands arms over and
  looks at a point. `UpperBodyClipOverTheGait` fails with the hand-off disabled (the arm jumps 70° in a frame).
- [x] c2. `LookAt(Vector3?)` / `LookAtWeight`: head, neck and chest share the turn towards a world point within
  `HumanoidLimits` (head most), through the inertializer when the target appears or clears; works on node rigs with
  only a head. Verified by: `LooksAtAPointWithinRange` (head yaw toward a point 60° to the side, inside the limits; a
  point behind is clamped; no `range` finding).
  Built: eased in and out over 2 × `BlendTime` (smoothstep) and followed at up to 300°/s rather than inertialized: a
  moving point (the camera) needs the same smoothing every frame, and an ease has no velocity jump at either end. The
  shares are head 0.5, neck 0.3 and chest 0.2. Each joint is clamped to its limits, and the remainder goes to the
  others. A rig without a chest turns its spine. `LooksAtAPointWithinRange` runs on the skinned rig and the robot (its
  `Torso` and `Head`): within 5° at 60°, clamped behind, back to the facing, no `range` or `spike`.
- [x] c3. The Demo: the skinned walker waves (the clip layer) and the robot looks at the camera. Verified by: Demo tests
  pass; screenshot looked at.
  Built: `RouteWalker.WaveWhileWalking` (the arms are the clip's on every other leg) and `LookAtCamera`; the wave is
  baked in `ProceduralLocomotionScene.Build` and saved in the scene. Demo tests 145 pass; the scene's README shot is
  updated (the walker waves on the hill, the robot looks back over its shoulder).

### Phase d: crowds (PR 8, `feature/procedural-locomotion-crowds`)

- [x] d1. Job path: each node's gait state in a pool; landing probes batched on the main thread before the job; `GaitCore`,
  pelvis, leg solve and pose build as an `IJobChunk` over the pool (per-thread scratch by thread index); rig writes on
  the main thread after. `ProceduralLocomotion3D.UseJobs` (default true when `Jobs.WorkerCount` > 1). Verified by: the
  existing procedural tests pass with jobs on and off and record identical poses (a determinism test).
  Built: `LocomotionCrowd`, one per tree: the first walker to process each frame updates them all (feet, probes and
  signals, then one `IJobChunk` of 8 walkers a chunk for the pose maths, then the inertializer and rig writes). The gait
  state stays in each node (the pool is the tree's list of walkers; the job touches no Node API); `GaitCore` steps with
  the feet on the main thread, since its timing decides lift-offs and probes; the job's temporaries are on the stack, so
  no per-thread scratch. `UseJobs` defaults to true (no workers: the job runs on the main thread); a one-chunk batch runs
  inline. Walkers with a `Simulator`, and in the editor, update on their own. `JobsAndTheMainThreadWriteIdenticalPoses`
  (twelve walkers, 420 frames, every written joint equal); the procedural tests pass with the default on and off.
- [x] d2. Level of detail by distance to the active camera (Full < 25 m, Reduced to 60 m, Far to 150 m every second
  frame with flat feet, Off beyond or not visible), thresholds exported. Verified by: `LevelOfDetailFollowsDistance`
  (levels switch at the thresholds; an Off character's phase still advances and it resumes without a `spike`).
  Built: `Detail` (`LocomotionDetail`), `FullDetailDistance`, `ReducedDetailDistance`, `FarDetailDistance`; the camera is
  read once a frame per tree. Not visible counts only beyond `FullDetailDistance` (a walker just behind the camera would
  blend in from a stale pose as it turns). Far keeps the analytic leg solve and drops the planted feet's roll search;
  every level change goes through the inertializer, legs included. The test also counts a Far walker's writes.
- [x] d3. `ProceduralCrowdAllocatesNothing` (1 000 walkers, jobs on, 600 frames, 0 B after warm-up) and
  `ProceduralLocomotionBenchmarks` gains a jobs parameter. Verified by: the gate passes; the benchmark runs
  allocations-only (0 B) and its µs per character is in the PR; `baseline.json` only on a quiet machine.
  Built: the gate runs a scheduler of its own (its workers' bytes counted) and a camera in a corner so all four levels
  are in use (24 s in Debug). Benchmark, short run on a loaded M5: 1 000 walkers 22.5 ms on the main thread, 20.5 ms with
  jobs (physics about 16 ms of it), 0 B; `baseline.json` untouched (the machine was not quiet).
- [x] d4. Docs: the shipped G1g.2 part of the proposal moves into `docs/animation/animation.md` with "Changes from the
  proposal"; proposal build log and task list; AGENTS.md, README and landing page features. State changes in the PR:
  G1g row 🚧 G1g.2 done.
  Built: `animation.md` › Crowds (G1g.2d), G1g.2's changes, costs; the proposal's crowd section and G1g.2 scenarios point
  there; `jobs.md` lists the locomotion job.

## Done when

- The seven G1g.2 scenarios of the proposal exist as unit tests with those names and pass, and so do this plan's
  `LooksAtAPointWithinRange` and `LevelOfDetailFollowsDistance`.
- `mfe anim gait` records walk, run, sneak, limp, a slope walk and a stairs walk with 0 errors and 0 warnings.
- `ProceduralCrowdAllocatesNothing` passes, and `procedural-walk` (with stairs) passes on `moltenvk` and `lavapipe`.
- All gates in `.agents/workflow.md` pass on each phase's PR.
- Four PRs are open or merged, each with a `## State changes` section; the last moves G1g to 🚧 with G1g.2 done.

## Open questions

- Does a kerb or stairs climb read as natural, or does it want key poses? The owner, on the Demo after phase b.
- Should `Blocked` also fire for a wall (the body stopped with the feet still cycling), or only for a step? Assumed step
  only, as proposed; the owner can widen it.

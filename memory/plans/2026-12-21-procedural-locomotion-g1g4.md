# Plan: Procedural locomotion G1g.4: motion matching

**Status:** in progress (approved 2026-12-21 with the four suggested decisions)
**Docs:** [Procedural animation proposal](../../docs/proposals/procedural-animation.md) (approved 2026-12-21;
Motion matching (G1g.4) and its scenarios), [Animation and skinning › Procedural locomotion](../../docs/animation/animation.md#procedural-locomotion-g1g),
[G1g.2 plan](2026-12-21-procedural-locomotion-g1g2.md), [G1g.3 plan](2026-12-21-procedural-locomotion-g1g3.md),
[Jobs](../../docs/engine/jobs.md)
**Started:** 2026-12-21

## Goal

A character on `ProceduralLocomotion3D` can play captured motion instead of the parametric gait: a `MotionDatabase` of
poses with a feature per frame is searched for the frame that best continues the current pose towards the trajectory
the character is asked for, and playback jumps there through the existing `Inertializer`. The procedural layer stays on
top: feet locked and fitted to the ground and stairs, strides warped to the body's real speed, shoves, falls and
injury from G1g.3, and the crowd's level of detail. This is how the motion gets the life of captured data (the look the
owner asked for: Rockstar's, reactive rather than canned) without giving up the reactions already built.

The owner approved starting it on 2026-12-21: a database recorded from our own procedural walker first, then support
for 100STYLE. **The engine supports 100STYLE but ships none of it** (the owner, 2026-12-21): it provides the BVH import,
the retarget and the database build tool, with docs; a game that wants 100STYLE downloads the dataset itself and builds
its own database. The engine's tests and the Demo use only a small database recorded from the procedural walker.

## Not in scope

- Learned motion matching, DeepPhase or any neural model, and any ML runtime (proposal open question 4: no ML
  dependency; a hand-written C# MLP is a later decision, not this plan).
- New NuGet dependencies. The BVH reader, the search and the database format are engine code; SIMD is
  `System.Numerics`/`System.Runtime.Intrinsics`.
- Motion matching for non-locomotion moves (vaults, climbs, combat): those stay authored clips (G1e root motion).
- Upper-body motion matching: the upper body keeps G1g.2's layers and look-at.
- Owned motion capture.
- The ECS migration (2.0): this plan names what survives it, it does not do it.

## Honest expectation

A database recorded from our own procedural walker cannot look better than the walker: it holds the same motion,
quantised into frames. Phases a to c prove the pipeline (features, search, switches, the procedural layer on top) on
data whose ground truth we own, and give tests exact clips to compare against. **The visible gain comes with captured
data (100STYLE)**, which a game builds itself. For the owner to judge the look, phase e records a side-by-side video
from a database built locally from 100STYLE; the video and that database stay on the machine, never committed.

## Data

- **100STYLE** (Ian Mason et al.; https://www.ianxmason.com/100style/, data https://zenodo.org/record/8127870):
  100 locomotion styles, BVH at 60 fps on a 28-bone XSens skeleton, about 1.5 GB of BVH. **CC BY 4.0**: commercial use
  allowed with attribution. Credit line, which a game that ships a database built from it must ship in its credits:
  "The 100STYLE Dataset - Ian Mason" (with the licence link: https://creativecommons.org/licenses/by/4.0/).
- **orangeduck/100style-retarget** (https://github.com/orangeduck/100style-retarget): the same motion retargeted to
  orangeduck's Geno skeleton, BVH and FBX. Its data is CC BY 4.0 too (its LICENSE, checked 2026-12-21), but its **Geno
  mesh is non-commercial research use only**: we may read its BVH, never ship or use the mesh. Using it would save
  writing the XSens map; the original is the safer source (one licence, one credit), so phase d reads the original.
- **Where the data lives:** nowhere the engine ships. No 100STYLE file or database built from it goes in this repo,
  the `MainframeEngine` NuGet package, the templates or the Demo zip. A game's developer downloads 100STYLE themselves
  (the docs give the Zenodo link, the licence and the credit line), puts it anywhere, and builds a database with
  `mfe anim motiondb build <their 100STYLE folder>/…`. The game commits only the **built** `.mfmotiondb` it uses, with
  its other assets, and the credit in its credits. The engine has no download command: the tool reads a folder.
- **The engine's own data:** the tests and the Demo use a small database recorded from the procedural walker with
  `mfe anim gait` (walk, run, sneak, limp, turns; well under 1 MB), built by a test helper or committed under
  `Examples/Demo/Assets/` and `Tests/Content`. It needs no credit.
- **Not** LaFAN1, AI4Animation's data or Mixamo (non-commercial or learned-use bans; proposal open question 3).

## Design (what the phases build)

### `MotionDatabase` resource and its file

- `MotionDatabase : Resource` in `MainframeEngine/Src/Animation/Matching/`, saved as `.mfmotiondb` (new
  `FileExtensions.MotionDatabase`; `FileExtensionRuleTests` covers the prefix). A binary file, versioned, little
  endian: a JSON header (version, frame rate, the humanoid bones it stores, feature layout and weights, the clip and
  tag ranges, the source credit) and flat float arrays: poses (canonical `JointAngles`-style humanoid rotations plus
  the hips' root-relative position, per frame), root motion (velocity and yaw rate per frame), and features. Read
  through `ContentFiles`, so it packs and streams like any asset.
- Poses are stored in **canonical humanoid terms** (G1c's `HumanoidRig`), so one database drives any mapped humanoid
  skeleton and the `Node3D` robots, as the gait does.
- Clip ranges carry tags (style name, `walk`/`run`/`idle`/…, mirrored or not) so a search can be limited to a style.
- The credit string is part of the file, and `mfe anim motiondb describe` prints it.

### Feature vector and normalisation

Per frame, in the character's root space (Clavet, GDC 2016; Holden's Learned Motion Matching paper's layout):

| Feature | Values |
|---|---|
| Future trajectory positions at +20, +40, +60 frames (1/3, 2/3, 1 s) | 3 × 2 (XZ) |
| Future facing directions at the same times | 3 × 2 (XZ) |
| Left and right foot positions | 2 × 3 |
| Left and right foot velocities | 2 × 3 |
| Hip velocity | 3 |

27 floats. Each feature group is normalised by its standard deviation over the database (mean removed), then
multiplied by a per-group weight (`MotionDatabase.Weights`, stored in the file; defaults from Holden's code, tuned by
tests). The query is built the same way at run time, from the current pose's feet and hips and the desired trajectory.

### Build step: `mfe anim motiondb`

- `mfe anim motiondb build <inputs…> -o <file.mfmotiondb> [--rig model] [--tag style] [--mirror] [--credit text]`.
  Inputs are animation libraries (`.mfres`) and, from phase d, BVH files or folders. Phase a reads clips recorded with
  `mfe anim gait` (`LocomotionRecorder`) and clips baked with `mfe anim bake`.
- `mfe anim motiondb describe <file>`: frames, clips, tags, size, feature statistics, credit.
- Mirroring (left/right swapped) doubles the data and removes handedness, as in Holden's pipeline.
- Each clip is run through `AnimationChecks` while building; a clip with errors (flips, spikes) is reported and
  skipped, never silently included.

### Search

- **Brute force first**, over the feature array, with `Vector256`/`Vector128` where the CPU has them and a scalar
  path where it does not; early-out per candidate once its partial cost passes the best so far. Measured in
  `MotionMatchingBenchmarks` (frames per microsecond, at 10 k, 100 k and 500 k frames). A bounding-volume tree or
  KD-tree over frame blocks (Holden's AABB acceleration) is added **only if** the measured brute force misses the
  budget: under 0.1 ms per search at the database size budget (decision 1), with one search every
  `SearchInterval` (default 0.1 s) per character.
- **0 B per frame:** the query, the candidate scan and the result live in arrays allocated when the database binds;
  `ProceduralLocomotionAllocationTests` and the benchmarks' allocation gate cover it.
- **Crowds:** the search is pure arrays (no nodes), so `LocomotionCrowd` runs it on the job workers with the pose
  maths, per chunk of walkers; signals stay on the main thread as in G1g.2d. Level of detail: `Full` and `Reduced`
  search at the interval, `Far` at twice it, `Off` not at all (the clock advances along the current clip).

### Switching and playback

- Playback advances along the database frame by frame. Each search compares the best candidate's cost with the
  current frame's continuing cost; a switch happens only if the candidate is better by `SwitchMargin` and is not within
  0.2 s of the current frame (no stutter on itself).
- A switch goes through the existing `Inertializer` (Bollo's quintic, `BlendTime`), the same one the gait's switches,
  LOD changes and get-ups use. No new blending code.

### The procedural layer on top

The database supplies the pose; `ProceduralLocomotion3D` keeps doing what only it can:

- **Body leads** (proposal decision 2): the body's velocity is the truth, the database's root motion is not applied.
  The desired trajectory comes from `Velocity`/`MoveTo`/`SetDirection` as now.
- **Stride warping:** the matched clip's speed is warped to the body's real speed (time scale within ±20 %, stride
  scaled for the rest), so feet do not slide.
- **Foot locking and ground fit:** the database's foot contacts (stored per frame, from foot height and speed) drive
  the existing foot states: a planted foot is locked where it landed, and the landing, ground, slopes, kerbs and stairs
  go through the same probes and `TwoBoneIk` as the gait. The checks' `slide` stays the test.
- **Reactions (G1g.3):** a push hands the legs to the procedural stagger (the capture-point steps) and blends back to
  matching once it is spent; a fall, the ragdoll and the get-up are unchanged and come back into matching through the
  inertializer.
- **Injury:** an injured leg uses the limp: with a `limp`-tagged range in the database, the search is limited to it;
  without one, the character falls back to the procedural `limp` style. Bracing and falling stay G1g.3's.
- **Upper-body layers and look-at** (G1g.2c) sit on top as they do on the gait.
- **Level of detail** as above; a walker far away may also fall back to the gait entirely (decision 3).

### Opting in

- `ProceduralLocomotion3D.Database` (`MotionDatabase?`, `[Export]`): null keeps today's gait, bit for bit. Set, the
  node matches whenever the requested style has data (`MotionDatabase.HasStyle`) and uses the gait otherwise.
- `MatchingStyle` (string, default empty: the whole database) limits the search to a tag; `Request(style)` sets it
  when the database has the tag.
- Read-outs for tests and the dev overlay: `IsMatching`, `MatchedClip`, `MatchedFrame`, `LastSearchCost`.

### Tests (outcomes only)

Engine 2.0 replaces Jitter2 with Jolt (the owner, 2026-12-21), so tests check outcomes: "the matched walk passes the
G1g.1 checks (ground, slide, spike, loop)", "a database built from one clip finds that clip's own frames", "turning
picks a turning clip", "0 B per frame", "a shove still staggers and the character comes back to matching", "no
`spike` across a switch". Feature extraction, normalisation and the search are pure maths the engine owns and may be
tested exactly. The BVH reader is tested against small hand-written BVH files committed under `Tests/Content`.

### What stays valid under the ECS migration

The file format, the feature layout and normalisation, the build tool, the BVH reader and retarget, and the search
kernel are data and pure functions on arrays: they move as they are. What changes is the opt-in on the node
(`ProceduralLocomotion3D.Database` and the playback state), which becomes a component and a system; the crowd's job
path already has the shape a system would have.

## Steps

Five phases, one PR each, each small enough for one GitHub issue. Each passes the gates in `.agents/workflow.md`
(render tests filtered while developing, the full `just test-render` before a push that changes rendering).

### Phase a: `MotionDatabase`, features and `mfe anim motiondb build` (PR 1, ≈ 1 week)

- [x] a1. `MotionDatabase` resource, `.mfmotiondb` (`FileExtensions.MotionDatabase`), reader and writer through
  `ContentFiles`. Verified by: a round-trip test; `FileExtensionRuleTests`.
- [x] a2. Feature extraction and normalisation from canonical poses. Verified by: exact tests on a synthetic clip
  (a straight walk's future trajectory is a straight line; normalised groups have unit spread).
- [x] a3. `mfe anim motiondb build|describe` from `.mfres` libraries (clips from `mfe anim gait` and `mfe anim
  bake`), mirroring, tags, credit, `AnimationChecks` gate. Verified by: a CLI test building walk/run/turn clips into a
  database and describing it.

  Built (a1–a3), with changes: the database is an `.mfres` with its frames in a `.mfmotiondb` data file next to it
  (as light probes), so it loads as a resource; the root is the hips smoothed over ±0.5 s; a foot is planted when its
  heel or toes are low and still; 100 k frames take about 21 MB.

### Phase b: search (PR 2, ≈ 1 week)

- [x] b1. Brute-force SIMD search with early-out and tag ranges, 0 B. Verified by: `FindsItsOwnFrame` (a query built
  from frame n of a clip returns n), tag-limited searches, scalar and SIMD agree.
- [x] b2. `MotionMatchingBenchmarks` at 10 k, 100 k and 500 k frames, with their allocation gate. Verified by: the
  numbers go in the PR and `animation.md`; a KD-tree/AABB plan only if over budget.

  Built (b1, b2), with changes: brute force missed the budget at 100 k frames (90 µs searching from a carry-on cost,
  0.2 ms without), so Holden's block bounding boxes (16 and 128 frames) went in: 36 µs at 100 k. `Search` takes a
  `maxCost` (the carry-on cost) and a skip range. No KD-tree.

### Phase c: playback in `ProceduralLocomotion3D`, the procedural layer on top (PR 3, ≈ 2 weeks)

- [x] c1. `Database`, `MatchingStyle`, search interval, switch margin, inertialized switches, read-outs.
- [x] c2. Stride warping, foot locking from stored contacts, ground and stairs fit through the existing feet.
- [x] c3. G1g.3 reactions and injury hand-offs; LOD intervals; the crowd's job path.
  Verified by: `MatchedWalkPassesTheGaitChecks` (a database recorded from the walker; the matched walk on hills and
  stairs passes ground/slide/spike/loop), `TurnPicksATurningClip`, `ShoveStaggersAndReturnsToMatching`,
  `MatchingCrowdAllocatesNothing`, `NoDatabaseIsTheGaitUnchanged` (poses identical to today's with `Database` null).

  Built (c1–c3), with these changes:
  - **The feet stay the node's.** Stride warping became playback warping: the clip plays at the body's speed, and the
    feet land where the gait's arc puts them. The stored contacts give the clip's phase (`GaitPhase`), and the clip
    plays a little faster or slower to keep that phase in time with the feet. Driving the feet's clock from the clip
    slid the feet by 10–12 cm instead.
  - **What the clip drives.** The pelvis's turn and tilt, the spine, head and arms. The pelvis takes a decaying offset
    at a switch, not the inertializer.
  - **No idle clips yet.** Standing is the gait.
  - **A phase b fix.** A skip range past a clip's end made `Search` throw.
  - Tests are named for what they check (`MatchedLocomotionTests`).

### Phase d: BVH import and retarget (PR 4, ≈ 1–1.5 weeks)

- [x] d1. A BVH reader (hierarchy, channels, Euler orders) in `Animation/Import/`, engine code, no dependency.
  Verified by: small committed BVH test files with known poses.
- [x] d2. Retarget into canonical humanoid poses through `HumanoidMap`/`HumanoidRig`: a map for the 100STYLE XSens
  skeleton (bone names, rest-pose correction, scale), root motion and foot contacts extracted. Verified by: a
  retargeted test clip passes the G1g.1 checks on the Demo character; `mfe anim render` contact sheet in the PR.
- [x] d3. `mfe anim motiondb build` takes BVH inputs (files or a folder, with a `--styles` filter on 100STYLE's folder
  names), and records the credit in the database when it reads 100STYLE.

Built (phase d): `Animation/Import/BvhFile.cs` and `BvhImport.cs` (`XsensMap`, `Retarget`), `mfe anim bvh`, and
BVH inputs to `motiondb build` (`--styles`; check errors cut out of long takes, pieces of a second or more kept; the
100STYLE credit when the XSens skeleton is read). The retarget clamps angles to `HumanoidLimits` and grounds the feet at
the 5th percentile. It was tried on 8 real 100STYLE takes downloaded to a scratch folder (Brogan's yes, 2026-12-21);
nothing from them is in the repo. Tests use our own XSens fixture. The d2 check on a retargeted walk on the Demo
character was run locally on 100STYLE (10 s windows, 0 errors), not as a committed test.

### Phase e: the Demo, the 100STYLE guide and the owner's video (PR 5, ≈ 1 week)

- [x] e1. The Demo's Procedural Walk gets a matched walker beside a gait walker, on the small database recorded from
  the walker (committed, under 1 MB). Verified by: Demo tests; the scene test still matches its builder.
- [x] e2. Docs: "Using 100STYLE" in `animation.md` (where to download it, CC BY 4.0, the credit line a game must ship,
  the `mfe` commands, the size budget, which styles suit locomotion); the shipped G1g.4 part of the proposal moves into
  `animation.md` with "Changes from the proposal"; AGENTS.md, README, landing page.
- [x] e3. Locally, not committed: build a database from 100STYLE within the size budget, tune the default feature
  weights on it, and record a side-by-side video (gait vs matched, the same route, a shove) for the owner. Verified
  by: the benchmark at that size in the PR; `git status` shows no 100STYLE file.
  State changes in the PR: the G1g row gains G1g.4 done.

Built (phase e): the Demo's `Matcher` on `walker_motion.mfres` (2,166 frames, 457 KB), "Using 100STYLE" in
`animation.md` with G1g.4's changes from the proposal, README and the landing page. Locally: the 132,110-frame
database (26 MB), search 0.57 ms whole and 0.06–0.14 ms per style, and the owner's video
`~/Desktop/g1g4-100style.mp4` (38 s). Feature weights stayed Holden's: lowering the feet's weight lowered costs but
did not change the switch rate. Real data wants a `SwitchMargin` of 2–3 (5–9 switches/s at 0.1). That is documented,
and the default is unchanged.

### Phase f: the database drives the legs too (PR 6, #465; the owner, 2026-12-21)

Phase e's video showed leg styles lost: a limp limps only above the hips. With `MatchLegs` the clip drives the legs as
well, and the procedural layer corrects them.

- [x] f1. `MatchLegs` (opt-in; off keeps phase c's upper-body matching and its tests). The feet lift and land on the
  clip's contact marks. The swing's height and sideways path come from the clip's ankle. The pelvis height comes from
  the clip, capped by what the planted feet reach. The swinging foot's pitch comes from the clip. The procedural layer
  still does the rest:
  - planted feet lock;
  - landings are probed on the real ground, ramps and stairs included;
  - strides follow the body's speed and turn (playback at the body's speed over the clip's).
  Reactions, injury and the Far level of detail go back to the gait, as in phase c. Verified by:
  - `MatchedLegsFollowTheClip`: a database recorded from a high-stepping gait, played by a default walker; the swing
    is about as high as the clip's, and without `MatchLegs` it is not.
  - The phase c outcome tests run with `MatchLegs` on as well: the gait checks, ramp and bumps, stairs, the shove's
    hand-over and back, and 0 B for 200 walkers on the job path.
- [x] f2. Locally, not committed: a video of upper-body against full-body matching on 100STYLE (Neutral, Old,
  Zombie, LimpRight, Strutting), on flat ground and then a ramp, with one shove, at `~/Desktop/g1g4-legs.mp4`.

Built (phase f): `MatchLegs` gives the clip's swing (height and sideways path, sampled at the node's swing progress)
and pelvis height (lower than the gait's only, by at most 4 % of the leg). The step timing stays the feet's clock. Two
tries at clip-timed steps slid, so the clip's contact marks only find its swings: lifting on its marks left planted
feet behind after switches (0.2 m), and easing the clock to its phase put toes into stair risers. A limp's uneven
timing is therefore not carried (phase g carries it another way). Video: `~/Desktop/g1g4-legs.mp4` (40 s).

### Phase g: a style's uneven step timing with `MatchLegs` (PR 7, #470; the owner, 2026-12-22)

Phase f's video showed LimpRight with and without `MatchLegs` looking the same: the limp is mostly its uneven steps,
and phase f did not carry them.

- [x] g1. The database measures each clip's step asymmetry from its contact marks when it loads
  (`MotionDatabase.StepAsymmetry`): the share of a cycle the right foot strikes later than half a cycle after the left,
  as the median over the clip's clean cycles. It is 0 unless the clip has 8 clean cycles, half its cycles are clean, and
  the quartiles agree on the side. The file format is unchanged, since the contacts were already stored.
  `mfe anim motiondb describe` prints it per clip.
- [x] g2. With `MatchLegs`, the playing clip's asymmetry becomes the gait's `GaitParameters.StrikeShift`, scaled by the
  match weight. The core moves it at most 0.3 cycles per cycle, so a switch of clips never restarts a step. The clip's
  contact marks still do not lift or land feet: the node's clock, foot locks and ground probes are as before.
- [x] g3. Even timing on stairs: while the drive slows for steep ground, or a step edge is ahead, the shift goes to 0.
  Uneven steps put toes into risers (phase f found the same with clip-timed steps).
- [x] g4. Tests, outcomes only: the measure (right, mirrored, even, too short, reload); a database recorded from a
  limping gait gives uneven time down per leg with `MatchLegs` and even without, with no slide; ramp and bumps, stairs,
  the shove and the 200-walker 0 B run also run on the uneven database; the core's shift never restarts a step.
- [x] g5. Locally, not committed: `~/Desktop/g1g4-limp-timing.mp4`, LimpRight upper body only beside LimpRight with
  `MatchLegs`, flat then a 9° ramp.

Built (phase g): measured on 100STYLE, LimpRight's two clips come to +0.089 and +0.100 (mirrored −0.094, −0.097), and
the other seven takes to 0. In the video's run the share of the time each foot is down, left/right: with `MatchLegs`
0.740/0.571 on the flat and 0.755/0.559 on the ramp; upper body only 0.668/0.640 and 0.660/0.654. Not carried: a
different step length per leg, and the clip's cadence and duty. A one-sided style mirrored under the same tag limps on
both sides in turn, so build such a style unmirrored.

### Phase h: leg style strength and step length per leg (#475)

The owner watched phase g's video and the limp pair still looked the same. He chose a strength dial and step length
per leg, with a video at 1x, 2x and 3x to pick from.

- `MotionDatabase.StepLengthAsymmetry(frame)`: per clip, measured at load from the ankle features at each strike, over
  the cycles the timing uses. The file format is unchanged, so existing databases load and gain it.
- `ProceduralLocomotion3D.MatchLegsStrength` (0–3, default 1 = as measured): scales the timing asymmetry, the step
  length asymmetry, the clip's swing height and side offset, and the pelvis drop.
- Step lengths: each landing moves along the travel, one foot ahead and one back, for what the timing does not already
  give.
- Limits so feet never slide or leave reach: strike shift ±0.25 and a swing speed cap above the clip's own value;
  landing offset 0.18 leg lengths; longer step one leg length; swing rise 0.35 leg lengths. Stairs, steep ground and
  an edge ahead keep even steps; above 1 the edge is seen 1.7 times as far ahead.
- `mfe anim motiondb build --mirror` warns on clips with a step asymmetry of 0.05 or more.
- Tests: `LegStyleGrowsWithTheStrength`; the ramp, bumps, stairs, shove and crowd cases at strength 3.
- Video (local, not committed): `~/Desktop/g1g4-limp-strength.mp4`, four LimpRight walkers (upper body only, 1x, 2x,
  3x), flat then the 9° ramp.

Built (phase h): in the video's run, foot down left/right and step left/right on the flat: upper body only 0.637/0.669,
0.260/0.259 m; 1x 0.762/0.549, 0.348/0.171 m; 2x 0.831/0.482, 0.405/0.108 m; 3x 0.848/0.472, 0.383/0.118 m. On the ramp:
0.659/0.654, 0.256/0.256 m; 0.756/0.559, 0.342/0.172 m; 0.837/0.473, 0.406/0.111 m; 0.899/0.409, 0.432/0.086 m. 2x and
3x are close because the limits saturate. Dead end: at strength 3 without the swing speed cap, the hip of the leg with
the short swing turned at 1785°/s on a 1.4 m/s walk; and extra swing height that did not follow the lift curve broke
the ankle range at landing.

Total: about 6–7 weeks of work, plus the owner's review of phase e's video.

## Decisions for Brogan

Settled (the owner, 2026-12-21): the engine ships no 100STYLE data; games download it and build their own databases;
the engine's tests and Demo use a database recorded from the procedural walker. The four below were settled on
2026-12-21 with their suggested answers:

1. **Database size budget** the docs recommend and the benchmarks target (shipped bytes and search cost). *Suggested:*
   ≤ 20 MB and ≤ 100 k frames (about 28 minutes at 60 fps), which brute force should search in well under 0.1 ms.
   *Decided 2026-12-21:* about 21 MB per 100 k frames is fine; the frame format stays as built.
2. **Source the BVH import targets first:** the original 100STYLE (one licence, our own XSens map) or orangeduck's
   retarget (same licence for the motion, saves the map; its Geno mesh is non-commercial and never used).
   *Suggested:* the original.
3. **Far walkers:** keep matching at a lower rate, or fall back to the gait beyond `ReducedDetailDistance`.
   *Suggested:* fall back (cheapest, and far walkers are small on screen).
4. **The owner's look check (phase e3):** may the local 100STYLE video be shared outside the machine (CC BY 4.0
   allows it with the credit on the video)? *Suggested:* yes, with the credit in the video's caption.

## Done when

- The proposal's G1g.4 scenarios and this plan's tests exist with those names and pass.
- Matching allocates nothing per frame, and the measured search cost is in `animation.md`.
- No new NuGet package and no ML runtime.
- No 100STYLE data, or database built from it, in the repo, the NuGet package, the templates or the Demo zip; the docs
  give the download link, the licence and the credit line a game must ship.
- All gates in `.agents/workflow.md` pass on each phase's PR; five PRs open or merged, each with `## State changes`.

## Open questions

- Feature weights: Holden's defaults or tuned per database? Decided in phase e on the owner's video.
- Does stride warping beyond ±20 % look worse than the gait fallback? Measured in phase c.

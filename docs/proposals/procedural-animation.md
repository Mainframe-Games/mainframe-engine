# Proposal: Procedural character animation (G1g)

**Status:** approved by the owner on 2026-12-21, open questions settled ([Open questions](#open-questions)). Plan:
[2026-12-21-procedural-locomotion-g1g1](../../memory/plans/2026-12-21-procedural-locomotion-g1g1.md).
**G1g.1 is built** (2026-12-21): what shipped, how feet roll, recording and checking, measured costs and the changes
from this proposal are in [Animation and skinning › Procedural locomotion](../animation/animation.md#procedural-locomotion-g1g).
The design below stays as the base G1g.2 to G1g.4 extend; G1g.1's recording section and scenarios moved out.
**G1g.2 is built** (2026-12-21, plan
[2026-12-21-procedural-locomotion-g1g2](../../memory/plans/2026-12-21-procedural-locomotion-g1g2.md)): switches,
turns, stairs, layers, look-at and crowds are in [Animation and skinning](../animation/animation.md#procedural-locomotion-g1g),
with G1g.2's changes from this proposal; its scenarios and the crowd design below moved out.
**G1g.3 comes before G1g.2b to d** (the owner, 2026-12-21: reactions first, on the node tree, no ECS). Plan:
[2026-12-21-procedural-locomotion-g1g3](../../memory/plans/2026-12-21-procedural-locomotion-g1g3.md), which adds
reactions that depend on injury. G1g.3 is built: [Shoves and staggers](../animation/animation.md#shoves-and-staggers-g1g3a),
[Falls and getting up](../animation/animation.md#falls-and-getting-up-g1g3b), [Injury](../animation/animation.md#injury-g1g3c) (with the
changes from this proposal).
**G1g.4 motion matching is built** (2026-12-21), plan
[2026-12-21-procedural-locomotion-g1g4](../../memory/plans/2026-12-21-procedural-locomotion-g1g4.md): the engine
supports 100STYLE but ships none of it. What shipped is in [Animation and skinning](../animation/animation.md#motion-databases-g1g4a),
with [Using 100STYLE](../animation/animation.md#using-100style-g1g4e) and G1g.4's changes from this proposal.
**Milestone:** G1g Procedural locomotion, a row under [3D animation](../milestones.md#3d-animation-).
**Pulled by:** MOTH's robots (#347): box-limbed humanoids on `Node3D` joint chains that walk, turn, stop and limp after
a knee hit (#313). That is why G1g.1 drives node chains as well as skeletons, and has a `limp` style.
**Depends on:** G1b skeletons and skinning, G1c's humanoid map and `TwoBoneIk`, G1e root motion, G9.10c active ragdolls,
ADR 0311 (`TwoBoneIk3D` on node chains and skeletons; `Ragdoll3D` drives and partial simulation), the job system (#242).
All of them have shipped.
**Related:** [Animation and skinning](../animation/animation.md), [Animation authoring](animation-authoring.md),
[Animation graph](animation-graph.md) (G17f), [Physics joints and ragdolls](../physics/physics-joints.md),
[Jobs](../engine/jobs.md).

## Problem

A game on the engine that wants a person walking around has two ways to get there today:

- **Hand-made or `mfe`-baked clips** played by an `AnimationPlayer`. Every motion is a clip someone made: walk, run,
  each turn, each start and stop, each step height. Clips are made for flat ground at one speed, so the feet slide when
  the body moves at another speed, and float or sink on slopes and stairs. Hiding that needs a blend space per gait, a
  state machine (G17f, not built) and IK at run time (`TwoBoneIk3D`, ADR 0311, places one limb; nothing decides where
  feet go).
- **Code that sets bone or joint rotations itself.** Every game writes its own. MOTH's robots do: a sine phase swings the
  hips and bends the knees, the feet slide at every speed but one and float on slopes, and the limp is half speed.

The owner wants characters that move like a Rockstar open-world game without keyframe authoring: game code asks for a
motion ("walk", "run", "turn", "stop", "climb steps") and the engine produces it at run time, on any humanoid rig, on any
ground, at any speed, for one hero or a crowd.

## Goals

- **Ask for a motion, get it.** `locomotion.Request("walk")`, `Request("run")`, `TurnTo(direction)`, `Stop()`. The engine
  makes the pose every frame. No clips are needed for locomotion.
- **Any humanoid rig, skinned or built of nodes.** Built on G1c's canonical space (`HumanoidRig`, `JointAngles`,
  `HumanoidLimits`): one gait works on every rig `HumanoidMap.Detect` maps, at its own proportions, and on a humanoid
  made of `Node3D` joints (MOTH's robots, the `Ragdoll3D` mannequin) with no `Skeleton3D`.
- **Grounded.** Feet plant and stay planted (no slide), land on the real ground (slopes, bumps, steps, stairs), and the
  pelvis, spine and arms move with the gait. The body leans into acceleration and turns.
- **Body-led.** A `CharacterBody3D` moves (by game code or by the node), and the animation follows its velocity. Control
  stays responsive and network-friendly; the pose adapts to the motion, not the other way round.
- **Fast and allocation-free.** 0 B per frame per character; a measured budget per character; crowds through the job
  system and a level of detail.
- **Physical reactions later.** A hit, a push or a fall goes through G9.10c's active ragdoll with the procedural pose as
  its target, Euphoria-style.
- **Agents can tune it.** The generated motion can be recorded into an ordinary `Animation`, checked by
  `AnimationChecks` and drawn as a contact sheet, so Claude can see and fix what it cannot watch.

## Non-goals

- **Matching GTA 6 with zero data.** No shipped game reaches photoreal human motion without motion capture (see
  [Research](#research)). Phases 1–3 aim at believable, grounded, responsive motion with no data. Phase 4 is the route
  to capture-quality motion and needs data; it is an owner decision ([open question 1](#open-questions)).
- **Non-humanoid rigs, quadrupeds and horses.** G1f first; a quadruped gait reuses the gait core later.
- **Faces, fingers beyond a relaxed hand, cloth, hair, secondary motion (spring bones).** Separate proposals.
- **Neural networks at run time and training infrastructure.** No ML runtime dependency (DeepMimic, AMP, PFNN are
  research references, not plans).
- **Editor work.** The editor's Game mode is frozen (ADR 0291). Tuning goes through `GaitStyle` resources, `mfe` and
  contact sheets.
- **Replacing clips.** Clips (made by hand, imported or baked by `mfe anim`) stay the way to do actions: wave, open a
  door, an emote. Phase 2 layers them over the locomotion.
- **The animation graph.** G17f is a clip state machine; procedural locomotion is a pose source. Neither depends on the
  other. A later graph can host a locomotion state.

## Research

Sources are listed in [Sources](#sources). Tags: **[official]** is Rockstar, NaturalMotion, a patent record, an SEC
filing or a talk by the people who built it; **[press]** a named outlet reporting developers' own words; **[unverified]**
wikis, fan analysis and inference. GTA VI claims below are from trailers, interviews and patents only.

### How Rockstar does it

- **Locomotion is data, a lot of it.** Rockstar gave about 55 000 animations for GTA V, about 300 000 for RDR2 and over
  600 000 for GTA VI, with a team for NPC animation alone [press: TechRadar on a New York Times interview]. GTA VI has
  close to a thousand animation sets for ambient activities alone [press: TechRadar, Mike Jones and Mark Tennant].
- **Picked by tags, not searched.** Take-Two's patent US11620781B1 ("virtual character locomotion", granted 2023,
  inventors from the RDR2 team) describes motion blocks (clips with attributes), motion types (styles such as injured or
  carrying), archetypes (a character's set of types), a blackboard the game writes, transition tables (blend rate, sync,
  allowed moves) and foot-fall and gait flags on clips so upper-body layers stay in step [official]. The RDR2 horse talk
  (GDC 2021) says the same in practice: clips carry the speed ranges they accept, gaits change in windows synced to
  footfalls, about 6 300 "motions" in one framework shared by people and animals [official talk; press write-up]. Motion
  matching is not mentioned anywhere; no Take-Two patent on it was found [official, negative search].
- **IK alone was not enough on slopes.** The horse team found plain IK made bodies and heads look wrong on inclines and
  added authored incline and decline clips (six blend spaces: incline, decline, flat × lead foot); slope comes from
  local geometry against the navmesh, with snow, water and mud depth detected [press write-up of the official talk].
- **Physics where contact cannot be authored.** NaturalMotion's Euphoria ("Dynamic Motion Synthesis": a simulated body
  with motor control that balances, braces, staggers, grabs wounds) did hits, falls and tackles from GTA IV on, while
  ordinary running stayed clip-based (NaturalMotion's morpheme) [press]. RDR2 still used Euphoria, extended to animals:
  riders dragged by a stirrup, enemies pulling at a lasso [press: Rockstar North's director of technology]. Whether GTA
  VI uses it is not confirmed [unverified]. Zynga bought NaturalMotion in 2014 [official: SEC filing] and stopped
  licensing Euphoria and morpheme to others in 2017 [press]: nobody can license it now.
- **Retargeting at run time.** GTA VI retargets animation on the fly so one set fits many heights and builds; fights and
  car seats were the hard cases [press: IGN interview with Rob Nelson, via PC Gamer]. A pending Take-Two patent,
  US20250095261A1 ("runtime retargeting"), solves ranked interaction constraints against approximate body and prop
  volumes [official]; that it is GTA VI's system is press inference [press: 80.lv].
- **Visible in GTA VI's trailers:** cloth, hair and soft-body secondary motion [press analysis of footage]. Traversal
  keeps momentum through vaults and climbs, with variants by how a move starts and lands [press: Mike Jones].

What this means here: Rockstar's quality is a huge, tagged clip library, a parametric blend and transition system, run
time retargeting, IK and terrain sampling on top, and an active ragdoll for contact. The part no one can buy is the
data. A procedural gait replaces the library for locomotion; the active ragdoll and the retargeting idea (one canonical
space for every body) the engine already has.

### Techniques that need no keyframes, or few

| Technique | Needs | Run time per character | Quality | Fit for a C# 0 B engine |
|---|---|---|---|---|
| **Procedural gait**: phase clock, stance/swing windows, world-locked plants, predicted landings, two-bone IK, pelvis drop, lean, arm counter-swing (Overgrowth, GDC 2014; Rain World, GDC 2016) | Nothing; tuned numbers, optionally a few key poses per gait (Overgrowth uses a handful) | < 20 µs [estimate] | Grounded, responsive, no foot slide by construction; robotic unless tuned; starts, stops and turns are the weak spots | Excellent: fixed structs, `TwoBoneIk` and `HumanoidRig` exist |
| **Physics-based control**: SIMBICON (2007, PD tracking of 2–4 poses with balance feedback), generalised biped control (2010, adds inverted-pendulum foot placement and virtual forces) | Nothing; careful tuning | 50–500 µs: about 15 bodies and high-rate substeps (the papers step at kHz rates) [estimate] | Physically reactive, stiff steady gait | As a reaction layer only: Jitter2 steps at 60 Hz with substeps, too coarse for balance-controlled walking; G9.10c's pose drives fit tracking a kinematic pose |
| **Motion matching** (Clavet and Zadziuk, GDC 2016, For Honor; The Last of Us Part II, GDC 2021) | 10–60 min of structured locomotion mocap; 1 h at 30 Hz ≈ 108 000 frames ≈ 24 MB of features (O3DE) | Searches a few times a second: 20–150 µs amortised with culling [estimate] | The AAA standard: natural starts, stops, plants and turns, bounded by the data's coverage | Good: SIMD scan over `float[]`, 0 B, one character per job, no ML. The blocker is data |
| **Learned motion matching** (Holden et al., SIGGRAPH 2020) | Same data plus training | Constant; memory 590 MB → ~17 MB (8.5 MB quantised) in their test | As motion matching | Later, if database memory matters; small MLPs are hand-writable in C# |
| **Phase-functioned and phase-manifold networks**: PFNN (2017), MANN (2018), Neural State Machine (2019), DeepPhase (2022) | GBs of mocap, GPU training (PFNN: 30 h) | PFNN: 0.8–1.8 ms and 10–125 MB | Very high on terrain | Poor now: data, a Python pipeline; reference code and data are non-commercial |
| **Physics imitation by RL**: DeepMimic (2018), AMP (2021), ASE (2022) | Mocap clips plus days of RL (AMP: 100–300 M samples, 30–140 h on 16 cores per policy; ASE: > 10 B samples, ~10 days on a V100) | High: physics plus a policy | High and robust | No: policies are tied to the simulator they trained in, not Jitter2 |
| **Inertialization** (Bollo, GDC 2018, Gears of War 4; Holden's spring and dead-blending posts) | Nothing | < 5 µs; only the target pose is evaluated | Better transitions than crossfades at lower cost | Perfect: a fixed per-bone offset array |

**What engines ship.** Unreal Engine's Motion Matching (the Pose Search plugin) became production-ready in 5.4 and runs
Fortnite; the Game Animation Sample ships 500+ animations for it (its licence for use outside Unreal is not verified).
Unreal keeps procedural layers on top: Stride Warping (stride scaled to capsule speed), Orientation Warping (legs turned
to the direction of travel, spine twisted back), Distance Matching (clip time from distance travelled), Control Rig
full-body IK and IK Rig retargeting. Unity's motion matching package (Kinematica) stopped at a 2020 preview and was
never released. Godot 4.6 brings IK back as a skeleton modifier; motion matching is third-party there.

**Data, if a later phase wants it.**

| Dataset | Licence | Usable in a shipped game |
|---|---|---|
| 100STYLE (Mason, Starke, Komura) | CC BY 4.0; ~4 M frames at 60 fps, 100 locomotion styles | Yes, with attribution. The best fit found |
| CMU Graphics Lab | Free for all uses, may ship in products, not resold (terms read from a mirror) | Yes; noisy, needs cleanup |
| Mixamo | Royalty-free in games; raw files not redistributable; **no training of ML models** (2021 terms) | Clips and a matching database yes; anything learned no |
| Ubisoft LaFAN1 | CC BY-NC-ND 4.0 | No |
| AI4Animation data | CC BY-NC 4.0 | No |

## Recommended approach

**A procedural gait generator in G1c's canonical space, driven by the body's velocity, with feet planted by ground
probes and `TwoBoneIk`; inertialization for discrete switches; the existing active ragdoll for reactions; motion
matching on data as an optional last phase that keeps the procedural layer for feet and warping.**

Why this and not the others:

| Option | Data | Run-time cost | Quality | Fit here |
|---|---|---|---|---|
| Procedural gait (phase, foot planting, IK) | none | low (µs, CPU) | believable, stylised at worst; grounded on any terrain | best first step: no data, uses G1c, 0 B is easy |
| Physics-based control (SIMBICON, PD ragdolls) | none | high (solver substeps per character) | robust reactions, unnatural steady walking | as a reaction layer only (G9.10c is ready for it) |
| Motion matching | 1–2 h of mocap, cleaned and tagged | low–medium (search per few frames, MB of data) | the AAA standard | phase 4; needs a data decision |
| Learned motion matching, PFNN, DeepPhase | mocap + offline training | low at run time (small MLPs) | very high | after motion matching, if memory matters |
| DeepMimic, AMP, ASE | mocap + hours to days of RL training | high (physics + policy per character) | high, robust | research; no |

- **It answers the request directly.** "Walk" is a gait with parameters (stride, cadence, duty factor, bob, sway, arm
  swing), not a clip. Any speed between walk and run is a blend of parameters at the same phase, so there are no
  blend spaces to author and no foot sliding to hide.
- **It builds on what exists.** `HumanoidRig` maps canonical angles to any rig; `HumanoidLimits` bounds them;
  `TwoBoneIk` solves the legs; `CharacterBody3D` gives velocity, floor and floor normal; `DirectSpaceState` finds the
  ground under each landing; `PhysicalBoneSimulator3D` already drives bones towards a target pose.
- **It is what AAA engines keep on top of data.** UE5's Motion Matching ships with stride warping, orientation warping
  and foot placement on top; RDR2 and GTA layer IK and Euphoria-style physics over their clips. Phase 1's layer stays
  useful when phase 4 adds data.
- **It is the cheapest per character.** One phase update, a handful of angle evaluations, two leg IK solves and a
  ground probe per step (not per frame).

```mermaid
flowchart LR
    G["Game code<br/>Request('walk') · TurnTo · Stop"] --> L
    B["CharacterBody3D<br/>velocity · floor · normal"] --> L
    L["ProceduralLocomotion3D<br/>intent → gait parameters"] --> GC["Gait core<br/>phase · footsteps · pelvis · spine · arms"]
    Q["DirectSpaceState<br/>landing probes"] --> GC
    GC --> IK["Feet: lock · TwoBoneIk · align to ground"]
    IK --> IN["Inertialization<br/>(discrete switches, G1g.2)"]
    C["AnimationPlayer clips<br/>upper-body layer (G1g.2)"] --> IN
    IN --> H["HumanoidRig → Skeleton3D"]
    H --> R["PhysicalBoneSimulator3D<br/>active ragdoll target (G1g.3)"]
    R --> S["Compute pre-skinning"]
    DB["Motion database<br/>(G1g.4, optional)"] -.-> GC
```

## Design

### From the caller

```csharp
public sealed class Npc : CharacterBody3D
{
    private ProceduralLocomotion3D _legs = null!; // child of the body; Skeleton = "Model/Armature/Skeleton3D"

    protected override void OnReady()
    {
        _legs = GetNode<ProceduralLocomotion3D>("Locomotion");
        _legs.DriveBody = true;         // the node sets Velocity; false: game code does
        _legs.Request("walk");          // or Request(Gait.Walk), Request("run"), Request("my_limp")
    }

    public void GoTo(Vector3 point) => _legs.MoveTo(point); // walks there, turns, stops on both feet (0.3 m)

    protected override void OnPhysicsProcess(float delta)
    {
        _legs.SetDirection(InputDirection());     // world XZ; zero = stop
        Velocity -= UpDirection * (9.81f * delta); // gravity stays game code's, as with root motion
        MoveAndSlide();
    }
}
```

- **`ProceduralLocomotion3D : Node3D`**, a child of a `CharacterBody3D` (its `Body`, the parent by default) with either
  a `Skeleton` path to a humanoid `Skeleton3D` or a `Joints` root of `Node3D` joints ([Rigs of nodes](#rigs-of-nodes)).
  On ready it builds a `HumanoidRig` (the `.mfmeta` `humanoid` overrides apply to skeletons) and reports a rig it cannot
  map through `GetConfigurationWarnings`, like other nodes.
- **Requests:** `Request(string gait)` picks a `GaitStyle` from `Styles` by name (`walk`, `run` and `sneak` built in;
  games add their own `.mfres`); `Request(Gait)` takes `Gait`, an enum of the built-in three. `SetDirection(Vector3)`
  and `SetSpeed(float)` steer (no `SetSpeed`: the style's `DefaultSpeed`). `TurnTo(Vector3)` turns on the spot.
  `MoveTo(Vector3, float stopDistance = 0.3f)` walks there and stops. `Stop()` stops on both feet.
- **`AutoGait`** (default true): when the body's speed leaves the requested style's speed range, the node moves to the
  style in `Styles` whose range holds it (a walk pushed to 3 m/s runs) and back when it slows; with false, the style is
  stretched past its range.
  `ClimbSteps` is not a request: steps and stairs are found by the probes and handled by every gait (G1g.2).
- **`DriveBody`** (default true): the node sets `Body.Velocity` towards the requested speed and direction, limited by
  the style's acceleration and turn rate, horizontal only, in its own `OnPhysicsProcess`. The node's `ProcessPriority`
  is 900 (lower runs first: after an `AnimationPlayer` at 0, before `PhysicalBoneSimulator3D` at 1000), so a body's
  `MoveAndSlide` uses the velocity set in the previous step: one step late, as with root motion, nothing lost. With
  false, game code moves the body and the node reads `GetRealVelocity()`; the gait follows whatever the body does
  (pushed, on a platform, sliding).
- **Signals:** `FootPlanted(foot, position, normal)` (`Foot`, a new enum: `Left`, `Right`; footstep sounds, decals, dust), `GaitChanged`, `Stopped`,
  `Arrived`; `Blocked` (a step too high, G1g.2) and `Fallen` (G1g.3).
- **Read-outs:** `Phase` (0–1 per cycle), `CurrentSpeed`, `IsFootPlanted(foot)`, `PlantedPosition(foot)`.
- **`Enabled`, `Weight`** (0–1, blends the procedural pose over whatever else wrote the skeleton this frame).
- **`WriteMask`** (`LocomotionParts` flags: `Legs`, `Pelvis`, `Spine`, `Head`, `Arms`; default all): the parts the node
  writes. The rest are left to game code or an `AnimationPlayer`; MOTH writes its own torso, head and arms for aiming and
  kneeling and sets `Legs | Pelvis`. The gait still computes the masked parts' motion for its balance (the pelvis lean),
  it only does not write them.
- **`HurtLeg`** (`Foot.Left` or `Foot.Right`, default `Right`): the leg a style's `Asymmetry` favours (the `limp` style).

### Rigs of nodes

MOTH's robots and the `Ragdoll3D` mannequin are humanoids whose joints are `Node3D`s with meshes hung under them: no
`Skeleton3D`, no skinning. `HumanoidRig` gets a second source for its rest frames and its writes:

- **Binding.** The node's `Joints` group has one `NodePath` per canonical joint it uses (`Hips`, `Spine`, `Chest`,
  `Head`, and per side `UpperLeg`, `LowerLeg`, `Foot`, `UpperArm`, `LowerArm`), like `TwoBoneIk3D`'s `Root`/`Middle`/`End`.
  Paths left empty are found by `HumanoidMap`'s name rules over the node hierarchy under `JointsRoot`; an explicit path
  always wins. MOTH binds `Pelvis` → `Hips`, `Torso` → `Spine`, `HipL` → `LeftUpperLeg`, `HipL/Knee` → `LeftLowerLeg`.
- **Required:** hips and both upper and lower legs, as for skeletons. Everything else is optional: an unmapped spine or
  arm gets no upper-body motion.
- **Rest pose.** The joints' local transforms when the node becomes ready (MOTH's elbows rest bent 15°). The character
  frame comes from them as for a skeleton: up from the feet to the hips, left from the right to the left upper leg.
- **Legs without an ankle.** When a side has no `Foot` joint, its foot is an end point: `LegEndOffset` in the lower
  leg's local space (default: the upper leg's length along the hip-to-knee direction; MOTH sets `(0, -0.44, 0)`). The
  end point plants and is solved by the leg IK like an ankle, and the foot gets no pitch to the ground.
- **Writes.** Local rotations, plus the hips' local position, set on the joints' `Node3D`s through the same 0 B path as
  bone writes. `RigidBody3D` parts of a simulating `Ragdoll3D` take these writes as their drive targets (ADR 0311), so
  G1g.3's reactions work on node rigs the same way.
- **Recording.** `LocomotionRecorder` writes node tracks (rotations, the hips' position) instead of bone tracks. The
  checks need a `HumanoidRig` over a skeleton, so node-rig tests measure the planted end points themselves (as the ramp
  scenario does).

### `GaitStyle` resource

A `Resource` (`.mfres`) of numbers, in canonical units (metres, degrees, seconds), scaled by the rig's leg length so one
style fits a child and an adult (Froude scaling: cadence ∝ √(g / leg length)):

- **Speed range**, **`DefaultSpeed`** (walk 1.4 m/s, run 3.5, sneak 0.8 for a 0.9 m leg) and, over speed: **cadence**
  (`Cadence · (speed / DefaultSpeed)^CadenceExponent`) and so the **cycle length** (speed / cadence: they always multiply
  to the speed); **duty factor** from `DutyFactorAtMin` to `DutyFactorAtMax` across the range (fraction of the cycle a
  foot is down: above 0.5 a walk with double support, below 0.5 a run with a flight phase).
- **Foot:** swing height, heel-strike pitch, toe-off pitch, the swing curve's ease, foot spacing (track width), toe-out.
- **Pelvis:** height (from leg length), bob (twice per cycle, phase-locked to mid-stance), sway (once per cycle), yaw
  and roll ranges, forward tilt by speed.
- **Upper body:** spine counter-rotation, lean into acceleration and into turns (from the lateral acceleration: lean =
  atan(a / g), clamped), arm swing (shoulder flex opposite to the hip), elbow bend by speed, head stabilisation (the
  head keeps its facing and level against the bob).
- **Slopes:** lean, stride and cadence by the ground's incline and decline, so a climb is shorter and bent forward
  and a descent shorter and held back, not only the same walk with IK on it (Rockstar's horse team found IK alone looked
  wrong on slopes; see [Research](#how-rockstar-does-it)).
- **Limits:** acceleration, deceleration, turn rate, and turn-on-spot step angle.
- **Asymmetry** (0–1, default 0): favours the node's `HurtLeg`. The hurt foot touches down 0.25 × asymmetry of a cycle
  late, so its stance is shorter (under half the other's at 1) and the healthy leg's step is short and quick; the hurt
  knee stays stiff in stance (`KneeStiffness`) and the pelvis dips onto it while it bears weight. Stride × cadence stays
  the speed. The built-in `limp` style is a slow walk at asymmetry 0.6.

Every angle stays inside `HumanoidLimits`. Built-in `walk`, `run`, `sneak` and `limp` styles are made in code
(`GaitStyle.Create(Gait)`); a game saves its own as `.mfres`.

### Each frame

```mermaid
flowchart TB
    A["1 · Intent: requested style, direction, speed<br/>(DriveBody: set Body.Velocity)"] --> B
    B["2 · Body state at the render pose: velocity, acceleration, yaw rate, floor normal"] --> C
    C["3 · Gait parameters: blend styles by speed at the current phase"] --> D
    D["4 · Advance the phase by cadence × dt"] --> E
    E["5 · Footsteps: at lift-off, predict the landing (body path at touch-down + track offset),<br/>probe the ground there; re-aim at mid-swing"] --> F
    F["6 · Feet: stance foot locked in world space; swing foot on its arc to the landing"] --> G
    G["7 · Pelvis from the feet and the bob; spine, arms, head in canonical angles"] --> H
    H["8 · Legs: TwoBoneIk to the feet, knees forward; feet pitched to the ground normal"] --> I
    I["9 · Write: HumanoidRig → Skeleton3D (0 B overload)"]
```

- **Timing.** The node updates in `OnProcess` from the body's interpolated render pose (physics bodies are interpolated
  outside `OnPhysicsProcess`), so the motion is as smooth as the frame rate, at `ProcessPriority` 900: after an
  `AnimationPlayer`, before `PhysicalBoneSimulator3D` and skinning. It writes about 22 bones (hips, spine, chest, upper
  chest, neck, head, and per side upper leg, lower leg, foot, toes, shoulder, upper arm, lower arm, hand); every other
  mapped bone keeps its rest.
- **Phase.** One cycle is two steps. The phase advances by cadence × dt; changing gait or speed changes the rate, never
  the phase, so walk ↔ run blends without a pop. Each foot is down while its phase is inside its stance window (the
  duty factor wide).
- **Foot planting.** A foot that touches down stays at its world position until lift-off, whatever the body does, so
  `footSlide` is zero by construction. If the body moves so the planted foot falls out of the leg's reach (a shove, a
  platform), the foot lifts early and steps (a "catch-up" step).
- **Landing spots.** At lift-off, the landing point is where the hip will be at touch-down (velocity × swing time,
  turned by the yaw rate) plus the track offset, probed with one downward ray (`DirectSpaceState.RayCast`, the body's
  collision mask, excluding the body) from hip height to a step's depth below. A mid-swing re-probe follows a change in
  direction. A hit too steep for the floor angle, or too high to step, makes the step shorter (G1g.1) or a step-up
  (G1g.2).
- **Pelvis.** Its height is the lower of the hip heights that keep both legs inside their reach, minus a small bend,
  plus the bob. On a slope or stairs this drops the pelvis into the lower foot, as people do.
- **Turning.** While moving, the body's yaw rate turns the landing spots and the pelvis yaw leads the shoulders. In
  place, `TurnTo` turns in steps of the style's step angle: the pivot foot stays planted and turns about its ball, the
  other foot steps (G1g.1: one rule for any angle; G1g.2: lead foot chosen by the turn's side, 180° turns in two steps).
- **Stopping.** `Stop()` decelerates and places the next foot beside the planted one at the track width; the cycle ends
  in double support and the phase holds. Starting from a stop, the first foot to step is the one on the side away from
  the direction of travel (moving to the left of the facing: the right foot); straight ahead, the foot further behind,
  the right one on a tie.
- **No pops in G1g.1.** Starting, stopping and changing gait blend the parameters continuously from the idle stance
  (speed 0), so G1g.1 needs no transition machinery.
- **Discrete switches** (start, stop, turn on the spot, a clip layered in, a ragdoll getting up) in G1g.2 go through
  inertialization: the pose offset at the switch decays to zero over 0.2–0.3 s on a critically damped curve per bone.
  It costs two quaternions and two vectors per bone, no second pose evaluation.

```mermaid
stateDiagram-v2
    [*] --> Idle
    Idle --> Starting: Request + direction
    Starting --> Moving: first step lands
    Moving --> Moving: gait or speed change (phase kept)
    Moving --> Stopping: Stop() / zero direction / Arrived
    Stopping --> Idle: both feet down
    Idle --> TurningInPlace: TurnTo
    TurningInPlace --> Idle: facing reached
    Moving --> Stepping: probe finds a step (G1g.2)
    Stepping --> Moving
```

### Where the code goes

- `MainframeEngine/Src/Animation/Procedural/`: `GaitStyle`, `GaitCore` (pure math over structs: phase, footsteps,
  pelvis, upper body; no nodes, unit-testable), `FootPlanter`, `Inertializer` (G1g.2), `LocomotionRecorder`.
- `MainframeEngine/Src/Scene/Nodes3D/ProceduralLocomotion3D.cs`: the node.
- `MainframeEngine/Src/Animation/Humanoid/HumanoidRig.cs`: a 0 B `ApplyPose` overload. Today's `ApplyPose` allocates a
  `Quaternion[]` per call and its canonical globals; the overload writes through scratch the rig owns. `ReadPose` gets
  the same treatment for the recorder. A second constructor over `Node3D` joints ([Rigs of nodes](#rigs-of-nodes)); the
  rest-frame maths is shared, reads and writes go through an internal seam with a skeleton and a node implementation.
- `Tools/MainframeEngine.Cli`: `mfe anim gait` (G1g.1d).

### Recording, checks and contact sheets

Built in G1g.1: [Recording and checking](../animation/animation.md#recording-and-checking). G1g.2 gives `AnimationCheckOptions` a
ground function (a height per XZ, sampled from the course) for slopes and stairs, and `mfe anim gait` a `steps` course.

### Threads and crowds

Built in G1g.2d: [Crowds](../animation/animation.md#crowds-g1g2d) (the job path and the level of detail, with its changes from
this design in [Changes from the proposal](../animation/animation.md#changes-from-the-proposal)).

### Physical reactions (G1g.3)

G9.10c's `PhysicalBoneSimulator3D` already pulls bones towards their animated pose with local drives and holds. With the
procedural pose as that animated pose:

- **Hit or shove** (`ApplyImpulse(bone, impulse, position)` on the node, like `Ragdoll3D.ApplyImpulse`): the hit bodies
  go dynamic with drives on, the pelvis hold weakens for a moment, and the gait core is told the body's capture point
  (where the centre of mass would come to rest, from its velocity: x + v·√(h / g)). If it is outside the support
  polygon, the next steps go towards it: a stagger, not a fall.
- **Fall:** past a lean the steps cannot recover, holds and drives fade to a passive ragdoll; `Fallen` fires.
- **Get up:** when the ragdoll rests, the node picks a face-up or face-down get-up clip (baked once with `mfe anim`,
  shipped with the engine content), inertializes from the ragdoll's pose into it, then back into the gait.

Active ragdolls need 2 physics substeps and cost solver time per body, so only characters near the camera or recently
hit simulate; the rest stay kinematic.

### Motion matching (G1g.4)

Approved by the owner on 2026-12-21. Plan: [2026-12-21-procedural-locomotion-g1g4](../../memory/plans/2026-12-21-procedural-locomotion-g1g4.md),
which has the full design, the phases and the decisions still open. In short:

- **`MotionDatabase`** (`.mfmotiondb`, `FileExtensions.MotionDatabase`): canonical humanoid poses, root motion, foot
  contacts and a 27-float feature per frame (future trajectory positions and facings at 1/3, 2/3 and 1 s, foot
  positions and velocities, hip velocity), each group normalised by its spread and weighted; clip ranges tagged by
  style; the source's credit inside the file.
- **Built by `mfe anim motiondb build`** from animation libraries (clips recorded with `mfe anim gait`, baked with
  `mfe anim bake`) and, once the BVH reader and the retarget through `HumanoidRig` exist, from 100STYLE's BVH.
- **Search:** brute force with SIMD and early-out, measured; a tree only if the measurement misses the budget. 0 B per
  frame, on the job workers for crowds, less often at lower levels of detail.
- **Switches** through the existing `Inertializer`.
- **The procedural layer stays on top:** the body leads, strides are warped to its speed, feet lock from the stored
  contacts and fit the ground and stairs through the existing feet, G1g.3's shoves, falls and injury hand the legs to
  the procedural layer and back, and layers and look-at sit on top.
- **Opt in** with `ProceduralLocomotion3D.Database`; null keeps the gait unchanged.
- **Data:** the engine supports 100STYLE (CC BY 4.0) but ships none of it (the owner, 2026-12-21). A game downloads it,
  builds its own database and ships the credit "The 100STYLE Dataset - Ian Mason". The engine's tests and the Demo use a
  small database recorded from the procedural walker, which cannot look better than the walker: the visible gain comes
  with captured data.
- No new NuGet dependency and no ML runtime.

## Scenarios

### G1g.1 Walk, run and turn on uneven ground

Built: each scenario is a test of the same name in `Tests/MainframeEngine.Tests/Animation/Procedural/`
(`ProceduralLocomotionTests`, `LocomotionCheckTests`, `ProceduralLocomotionAllocationTests`), and the render test
`procedural-walk`.

### G1g.2 Steps, stairs, starts, stops and layers

Built: each scenario is a test of the same name in `Tests/MainframeEngine.Tests/Animation/Procedural/`
(`ClimbsAndDescendsStairs`, `StepsUpAKerb` and `BlockedByAStepTooHigh` in `ProceduralStairsTests`;
`StartLeadsWithTheFootAwayFromTheTurn` and `HalfTurnInTwoSteps` in `ProceduralSwitchTests`; `UpperBodyClipOverTheGait`
in `ProceduralLayerTests`; `ProceduralCrowdAllocatesNothing` in `ProceduralLocomotionAllocationTests`). What shipped:
[Switches and turns](../animation/animation.md#switches-and-turns), [Steps and stairs](../animation/animation.md#steps-and-stairs),
[Crowds](../animation/animation.md#crowds-g1g2d).

### G1g.3 Physical reactions

- Given a walking character, when a shove of 100 N·s (about 1.4 m/s on a 70 kg body) hits its chest from the side, then
  it staggers with at least one step towards the capture point and returns to the walk within 2 s without falling. Test:
  `ShoveCausesAStagger`.
- Given the same character, when a shove of 400 N·s hits, then it falls into a passive ragdoll and `Fallen` fires. Test:
  `LargeShoveFalls`.
- Given a fallen character at rest, when it gets up, then it ends standing in the idle pose with both feet planted and
  no `spike` finding in the recorded transition. Test: `GetsUpFromFaceUpAndFaceDown`.

### G1g.4 Motion matching

- Given a database built from one recorded clip, when the query is that clip's frame n, then the search returns frame n.
  Test: `FindsItsOwnFrame`.
- Given a walker with a database recorded from the procedural walker, when it walks the G1g.1 hills and the G1g.2
  stairs, then the matched walk passes the ground, slide, spike and loop checks. Test: `MatchedWalkPassesTheGaitChecks`.
- Given a matching walker walking straight, when it is asked to turn 90°, then it switches to a turning clip within
  0.2 s with no `spike`. Test: `TurnPicksATurningClip`.
- Given a matching walker, when a 100 N·s shove hits its chest, then it staggers as in G1g.3 and is matching again
  within 3 s. Test: `ShoveStaggersAndReturnsToMatching`.
- Given a crowd of matching walkers, when it walks, then no frame allocates. Test: `MatchingCrowdAllocatesNothing`.
- Given a walker with no database, then its poses are those of the gait, unchanged. Test:
  `NoDatabaseIsTheGaitUnchanged`.

## Testing

- **Unit (headless, no GPU), `Tests/MainframeEngine.Tests/Animation/Procedural/`:** the scenarios above, on the test
  character (`SkinnedCharacter`, 31 bones), a second rig the same generator writes (`TallCharacter`: 1.3× the height,
  A-pose rest, VRM names; committed with a `TheCommittedCharacterMatchesTheGenerator`-style check) and a MOTH-shaped
  robot of `Node3D` joints built in code (`NodeRobot`, no asset), with physics through
  `HeadlessHost` and a fixed step so runs repeat exactly. `GaitCoreTests` cover the pure math (phase, duty factor,
  Froude scaling, landing prediction, lean) without nodes.
- **Checks:** every locomotion scenario records its motion with `LocomotionRecorder` and runs `AnimationChecks` (Motion
  root): `footSlide` (tolerance 2 cm), `range`, `flip`, `spike`, and `ground` on flat ground only (it measures against
  the rest pose's lowest foot). Ramp and bump scenarios in G1g.1 measure the ground themselves (the probe after the
  fact); G1g.2's ground function brings `ground` to them and to the stairs. A finding fails the test.
- **Allocation gate:** `ProceduralLocomotionAllocatesNothing` (G1g.1: 100 characters walking, turning and stopping over
  600 frames, 0 B after warm-up, with `MoveAndSlide` and skinning palettes), then the 1 000-character crowd (G1g.2).
- **Benchmark:** `ProceduralLocomotionBenchmarks` (1, 100, 1 000 characters; µs per character; 0 B), added to
  `baseline.json` on the machine that records it.
- **Render:** `procedural-walk`, a golden of characters at fixed times, mid-stride on flat ground and on the ramp
  (G1g.1), a third on stairs added with G1g.2 (a golden update), shadows on, self-checking that the planted foot's sole
  touches the surface. Goldens for `moltenvk` and `lavapipe`.
- **Contact sheets:** `mfe anim gait` + `mfe anim render` for `walk`, `run`, `sneak`, attached to the PR for a person
  to look at.
- **Demo:** a `procedural_locomotion` scene: characters walk a path over a ramp and bumps (a skinned one, a box robot of
  nodes and a limping one), one follows the mouse with `MoveTo` (G1g.1); stairs join with G1g.2 and a character to shove with G1g.3. `just demo-screenshots` captures it.

### Costs per character (estimates; G1g.1's measured costs are in [Costs](../animation/animation.md#costs))

| Work | Per frame | Notes |
|---|---|---|
| Gait core (phase, parameters, pelvis, upper body) | ~2–4 µs | ~22 written bones, a few sin/cos each |
| Leg IK + foot align (`TwoBoneIk` × 2) | ~1–2 µs | |
| Pose write (`HumanoidRig` 0 B overload) | ~2–4 µs | one quaternion multiply chain per bone |
| Ground probes | ~2 rays per step, not per frame | ~4 rays/s walking, ~6 running |
| Inertialization (G1g.2) | ~1 µs | only while an offset decays |
| Active ragdoll (G1g.3) | 20+ bodies, 2 substeps | only near or hit characters |
| Memory | ~4 KB | pose, scratch, offsets (55 canonical bones at most), styles shared |

That is roughly 5–10 µs per full-detail character on one core, so 100 characters at full detail cost under 1 ms, and a
1 000-character crowd with the level of detail and the job path stays in a few milliseconds spread over workers. Skinning
(already measured by `skinned-crowd`) costs more than the animation.

## Risks

- **"Robotic" look.** The known weakness of procedural gaits, and the owner's bar is photoreal. Mitigation: tuning
  through contact sheets and the human check; key poses (open question 5); motion matching (G1g.4) if still short.
- **Slopes and stairs look wrong with IK alone** (Rockstar's own finding for horses). Mitigation: slope posture
  parameters in G1g.1, stairs as planned steps in G1g.2, and the checks' ground function to measure it.
- **Starts, stops and turns are the hardest part** of any gait system. Mitigation: they are scenarios in G1g.1 (simple
  rules) and get inertialization and lead-foot rules in G1g.2.
- **Body and animation disagree.** A body stopped dead by a wall leaves a foot mid-swing. Mitigation: catch-up steps,
  and the planted foot never moves; the checks measure slide.
- **Crowd cost.** Estimates, not measurements. Mitigation: G1g.1's benchmark and allocation gate, the level of detail
  table and the job path in G1g.2.
- **Active ragdolls are expensive** (2 substeps, ~20 bodies). Mitigation: only near or hit characters simulate.
- **Node rigs have less to work with.** No ankle means no foot pitch, and box limbs show any knee or hip error at once.
  Mitigation: the `NodeRobot` scenarios and the Demo's box robot; MOTH can add ankle joints if the human check wants
  feet that roll.
- **Allocation in today's G1c code.** `HumanoidRig.ApplyPose` allocates per call. Mitigation: G1g.1a adds the 0 B
  overloads first; the allocation gate covers them.

## Human checklist

- [ ] Walk, run and sneak look like a person, not a robot, at 1×, ½× and 2× speed (owner, on the Demo scene).
- [ ] The limp reads as hurt, and MOTH's box robots walk well in the game (owner, in MOTH).
- [ ] Turns and stops feel responsive with a gamepad; no visible foot slide or float on the ramp and stairs.
- [ ] The shove and fall read as physical (G1g.3).
- [ ] Contact sheets of each style look right on both test rigs.

## Task list

- [x] **G1g.1 Walk, run and turn on uneven ground** (≈ 2 weeks)
  - [x] a. `HumanoidRig.ApplyPose`/`ReadPose` 0 B overloads; `HumanoidPose` reused; the rig over `Node3D` joints
        (rest frames, end points, writes).
  - [x] b. `GaitStyle` + built-in `walk`, `run`, `sneak`, `limp` (asymmetry); `GaitCore` (phase, footsteps, pelvis,
        upper body) with unit tests.
  - [x] c. `ProceduralLocomotion3D`: requests, `DriveBody`, probes, foot planting, leg IK, turns in place, stop,
        `MoveTo`, signals, warnings, `Joints` binding, `WriteMask`, `HurtLeg`.
  - [x] d. `LocomotionRecorder`, the `TallCharacter` test rig, checks in tests, `mfe anim gait`; allocation gate,
        benchmark, `procedural-walk` golden (flat, ramp), Demo scene (ramp, bumps, `MoveTo`); `docs/animation/animation.md`
        section, landing page and README.
- [x] **G1g.2 Steps, stairs, starts, stops, layers, crowds** (≈ 2–3 weeks): step-up/down and stairs, lead-foot starts
      and two-step turns, `Inertializer`, stairs in the golden and the Demo, upper-body clip layer with a bone mask,
      look-at, checks' ground function, job path and level of detail.
- [x] **G1g.3 Physical reactions** (≈ 2–3 weeks): the active ragdoll following the procedural pose, capture-point
      staggers, falls, get-up clips (baked with `mfe anim`), the shove in the Demo scene.
- [x] **G1g.4 Motion matching** (≈ 6–7 weeks, five PRs; [plan](../../memory/plans/2026-12-21-procedural-locomotion-g1g4.md)):
      `MotionDatabase` and `mfe anim motiondb`, the search, playback under the procedural layer, BVH import and
      retarget, the Demo and the 100STYLE guide.

## Open questions

Settled with the owner on 2026-12-21: every recommended answer below is the decision. Also decided then: MOTH's robots
pull the work (#347), so G1g.1 drives `Node3D` joint chains as well as skeletons ([Rigs of nodes](#rigs-of-nodes)) and
ships a `limp` style; stairs stay in G1g.2.

1. **Is capture-quality motion (G1g.4) on the roadmap, accepting it needs data?** Pure procedural motion will not reach
   GTA VI's look: Rockstar's comes from hundreds of thousands of clips. *Recommended:* yes, as an optional last phase,
   started only when a game needs it; G1g.1–G1g.3 stay useful under it as the feet, warping and reaction layers.
2. **Who leads, the body or the animation?** *Recommended:* the body (capsule velocity), with `DriveBody` for "ask for a
   walk". It keeps control responsive, works with `MoveAndSlide`, navigation agents and networking, and needs no root
   motion. Clip root motion (G1e) stays for authored moves (vaults, climbs).
3. **Which data for G1g.4?** *Recommended:* first a synthetic database from the recorder and `mfe`-baked clips (free,
   licence-clean), then 100STYLE (CC BY 4.0) retargeted through `HumanoidRig`; owned capture later. Never LaFAN1 or
   AI4Animation data (non-commercial); never Mixamo for anything learned.
4. **A neural runtime later (learned motion matching, DeepPhase)?** *Recommended:* no ML runtime dependency; if it ever
   comes, a hand-written C# MLP at 0 B on licence-clean training data, decided at G1g.4.
5. **Key poses per gait?** Overgrowth gets much of its life from a few hand-set poses on the cycle. *Recommended:* G1g.1
   is pure parameters; G1g.2 lets a `GaitStyle` take optional key poses (contact, passing) written as G1c pose scripts,
   blended by phase, if the human check finds the parameters robotic.
6. **Slopes: parameters or clips?** Rockstar's horse team found IK alone looked wrong on slopes and added incline and
   decline clips. *Recommended:* incline and decline posture parameters in `GaitStyle` (lean, stride, cadence by slope)
   in G1g.1, judged in the human check; optional key poses (question 5) if that is not enough.
7. **Names and request form.** *Recommended:* `ProceduralLocomotion3D`, `GaitStyle`; `Request(string)` for scenes and
   scripts plus `Request(Gait)` for code; "climb steps" is automatic, not a request.
8. **Networking.** *Recommended:* replicate nothing new; each peer runs the gait from the replicated body (position,
   velocity) and the requested style (one byte). Phases may differ between peers; nobody can see two screens at once.
9. **Where in the roadmap?** *Recommended:* a G1g row under 3D animation, after the rendering work in flight; G1g.1 next
   when a game asks for walking people (ADR 0290: a game's issue starts engine features), or sooner if the owner wants
   it for a showcase. *Decided:* MOTH asks (#347); G1g.1 is next.

## Build log

- **2026-12-21, G1g.1c (the node).** Dead ends:
  - A swing re-aimed on its landing frame with a whole swing time left put the foot far ahead. Swing progress is now
    monotonic and lands at 1, re-aimed only while the timing is in swing.
  - Re-aiming during an in-place turn step bypassed the `TurnStepAngle` clamp (49° steps). The clamp is now applied
    to every aim, relative to the step's start yaw.
  - A swing leg near straight then bent in one frame spiked the knee past 1500°/s. The swing reach is capped below
    full length, and the pelvis height is smoothed with only planted feet as a hard limit.
  - Starting the cycle at the first foot's lift let the body leave the standing foot behind before it lifted (a
    0.11 m slide on the robot). The clock now starts 40 % into the first swing.
  - With `DriveBody`, steering from `body.Velocity` read back `MoveAndSlide`'s slope-clipped velocity and the body
    stalled at the foot of a 15° ramp. The node steers its own commanded velocity.
  - Test ground: a thin rotated box lets a capsule slip under its edge; ramps are solid wedges. Godot's
    `RotationDegrees.X = +θ` lowers the +Z end.
- **2026-12-21, G1g.1d (recording, gates, showcase).** Dead ends:
  - A foot pitched about its ankle put the toes 5 cm under the ground at heel-off. Feet roll about the ball or the heel.
  - Rolling the foot only for the gait's pitch let the ankle pass 30° of dorsiflexion as the body moved over a planted
    foot (the knee folded to 56°). The heel now rises once the ankle reaches 12°.
  - Letting the rolled feet raise the pelvis above a straight leg made mid-stance feet roll for no reason. The rocker
    allowance is capped at the straight-leg height.
  - Clamping planted feet to the ankle's range broke the slope and bump tests (a foot on a 15° ramp needs more). Only
    swinging feet, and a foot's twist up on its ball, are clamped.
  - A 90° turn at walking speed twisted the stance foot past its range at the end of stance. A planted foot pivots
    about its ball past 30° while walking (only while walking: standing, it broke the in-place turn's capped steps), the
    landing yaw stays within 30° of the body's facing, and the walk turns at 150°/s. Sharper turns at speed are G1g.2's
    turn steps.
  - Knee spikes past 1500°/s at lift-off: the foot's pitch snapped from its planted roll to the swing's (3 cm of ankle
    drop in a frame), and the swing's reach cap shortened the leg by 3 % at once. The pitch now carries over and is
    rate-limited, and the cap comes in as `sin²`. A `sin²` swing height looked better on paper but kept the sneak's foot
    low enough to count as sliding.
  - The checks saw a 1 cm ground error that was the capsule's collision margin (the body hovers 1 cm). `mfe anim gait`
    stands the model on the floor; the tests give the ground tolerance that slack.
  - The "tall" rig at `unitsPerMetre: 1.3` was the same 1 m character in different units (Froude scaling saw no change).
    It is a centimetre rig scaled to 1.3×.
- **2026-12-21, G1g.2a (switches, starts, turns, run landing).** Dead ends:
  - Inertializing every written part slid planted feet (5 cm on the robot): the legs are solved to feet that never
    jump, and an offset on them moves the foot. Gait switches leave the legs and pelvis out.
  - Taking the last shown pose as the source left every switch a frame behind (the offset was one frame of motion, decaying
    as lag). The source is carried on by its velocity, so a switch that changes nothing leaves no offset.
  - Landing the run 60 % as far ahead left the take-off foot further behind, and the hips dropped 7 cm before take-off;
    80 % removed both drops. The run's `physics` warnings were mostly the check: it took a heel strike, toes up, for the
    air. It now counts the heel.
  - Half-turn steps of 1.5 step durations turned the body at 247°/s, past the checks' root yaw rate; they take 2.2.
  - The walk's `TurnRate` stays 150°/s (the plan said back to 240): the checks' root yaw rate is 180°/s.
  - A 90° turn at walking speed crossed the tall rig's legs: the swing's straight line from lift-off (behind, on the old
    heading) to landing (ahead, on the new one) passed inside the body. Landings aim at the hips' mid-stance on the arc,
    and a swinging foot keeps to its side. The outstretched trailing leg then folded at lift-off (knee 1761°/s): a
    swinging knee bends at most 900°/s.
- **2026-12-21, G1g.2b (ground, kerbs and stairs).** Dead ends:
  - The capsule could not climb a riser at all: `MoveAndSlide` only snapped down. The engine gained
    `CharacterBody3D.MaxStepHeight` (Unreal's `StepUp`). Without perching, a capsule whose round bottom rested on a
    nosing read as off the floor for 108 frames of a flight; a rounded edge counts as floor when walkable ground is found
    just beyond it. A 50 cm block was climbed by perching on its edge until the step's height was measured from the floor
    the body left.
  - The foot probe reached half a leg below the body: down stairs it missed the next tread and planted the foot in the
    air at the body's height. It reaches a leg.
  - The body ran ahead of feet taking a tread at a time (0.9 m on the way down, the trailing foot dragged 37 cm): a speed
    from the step height alone was not enough. A leash on the front and back planted feet holds the body to them, also
    while the feet stand on different levels at the top and bottom of a flight; measuring the grade only ahead released
    the speed at the top while the trailing foot was still on the stairs.
  - Clearance from the planned pitch let the toes cut the top tread: the ankle's range draws a trailing foot up to 40°
    more toes-down than planned. The drawn pitch is the one used, and it carries into the landing (a foot planted from
    it had jumped 9° of dorsiflexion).
  - Heel strikes on a tread overbent the ankle by 10°; steps up or down land flat. A planted foot ahead on the higher
    tread passed its dorsiflexion as the body rose over it: it rolls onto its ball within the ankle's range.
  - A 4 cm look-ahead past the toe tip held a foot landing just short of a riser 18 cm up, then dropped it; a foot
    stepping down over an edge in the usual second-half descent crossed the edge in the last frame and dropped 17 cm (knee
    1580°/s). The look-ahead fades with the lift, and a step down moves over the edge by 70 % of the swing first.
- **2026-12-21, G1g.2d (crowds).** Dead ends:
  - A batch of one walker scheduled as a job took twice the main thread's time (29 µs against 14): waking a worker costs
    more than one walker's pose. A batch of one chunk runs inline.
  - The job only took 10 % off a 1 000-walker frame: physics (each capsule's `MoveAndSlide`, single-threaded) is about
    16 ms of its 20, and the rig writes, kept on the main thread by design, cost more than the pose maths. Moving the
    inertializer and the rig's canonical-to-local maths into the job is the next step if crowds need it.

## Related

- [Animation and skinning](../animation/animation.md): `Skeleton3D`, `AnimationPlayer`, root motion, the G1c humanoid map,
  `TwoBoneIk`, checks, the `mfe` CLI.
- [Animation authoring](animation-authoring.md): pose scripts and the `animate` skill (get-up clips in G1g.3).
- [Animation graph](animation-graph.md): clip state machines (G17f); its open question on inertialization.
- [Physics joints and ragdolls](../physics/physics-joints.md): active ragdolls (G9.10c, ADR 0235).
- [Jobs](../engine/jobs.md): `IJobChunk` for the crowd path.
- [Speed and image quality](speed-and-image-quality.md): the owner's priorities this proposal follows.

## Sources

Read for this proposal on 2026-12-16. Paraphrased; no text is reproduced.

**Rockstar, NaturalMotion, Take-Two**

- Euphoria in GTA IV, NaturalMotion's announcement (Game Developer):
  <https://www.gamedeveloper.com/pc/product-i-grand-theft-auto-iv-i-using-naturalmotion-s-euphoria>
- Oxford University Innovation on NaturalMotion and GTA IV: <https://innovation.ox.ac.uk/?p=8954>
- Euphoria vs morpheme, NaturalMotion interview (GamesRadar): <https://www.gamesradar.com/walk-this-way>
- Euphoria behaviours (fan wiki) [unverified]: <https://gta.wiki/w/Euphoria>; DMS white paper copy [unverified]:
  <https://www.scribd.com/doc/36401342/Euphoria-3D-White-Paper-Dms>
- RAGE and Bullet (wiki, forum-sourced) [unverified]: <https://en.wikipedia.org/wiki/Rockstar_Advanced_Game_Engine>,
  <https://en.wikipedia.org/wiki/Bullet_(software)>
- Zynga acquires NaturalMotion (SEC 8-K exhibit):
  <https://www.sec.gov/Archives/edgar/data/0001439404/000119312514028639/d666592dex991.htm>
- NaturalMotion ends licensing (PocketGamer.biz): <http://www.pocketgamer.biz/naturalmotion-ends-commercial-tech-licensing-business/>
- Euphoria in RDR2 (Wccftech, on VG247's interview): <https://wccftech.com/rockstar-euphoria-evolved-rdr2/>
- "Making the Believable Horses of Red Dead Redemption II", GDC 2021: <https://gdcvault.com/play/1027230/AI-Summit-Making-the-Believable>;
  write-up (Game Developer): <https://www.gamedeveloper.com/design/rockstar-s-quest-for-the-ultimate-video-game-horse>;
  PC Gamer feature: <https://www.pcgamer.com/the-mind-boggling-work-that-went-into-red-dead-2s-incredibly-lifelike-horses>
- Animation counts, GTA V / RDR2 / GTA VI (TechRadar on a NYT interview):
  <https://techradar.com/gaming/rockstar-reveals-it-built-a-gta-6-team-that-focused-solely-on-creating-more-realistic-npcs-with-over-600-000-animations-twice-as-many-as-red-dead-redemption-2-had>
- GTA VI ambient animation sets (TechRadar):
  <https://techradar.com/gaming/there-are-close-to-a-thousand-animation-sets-for-ambient-activities-how-rockstars-gameplay-animation-makes-gta-6-a-fully-living-and-breathing-world-from-breathtaking-foot-chases-to-details-like-how-characters-open-a-door>
- GTA VI traversal (TechRadar):
  <https://www.techradar.com/gaming/traversal-is-far-more-fluid-than-anything-weve-achieved-before-gta-6-dev-explains-how-leonida-demanded-faster-pacing-in-our-world-of-realism-compared-to-red-dead-redemption-2s-appropriate-slower-heartbeat>
- GTA VI runtime retargeting and body types (PC Gamer, TechRadar):
  <https://www.pcgamer.com/uk/games/grand-theft-auto/gta-6-needed-a-dedicated-team-to-make-sure-all-its-different-body-types-could-share-animations-it-was-a-huge-team-effort/>,
  <https://www.techradar.com/gaming/gta-6-vice-president-of-animation-says-rockstar-decided-early-on-to-push-the-variation-in-character-sizes-and-body-types-which-meant-animators-had-to-adopt-new-techniques-compared-to-a-traditional-approach>
- GTA VI Trailer 2 (Game Informer): <https://www.gameinformer.com/2025/05/06/rockstar-just-unveiled-the-second-grand-theft-auto-vi-trailer>;
  cloth analysis (GamesRadar): <https://www.gamesradar.com/games/grand-theft-auto/my-new-favorite-detail-in-gta-6-trailer-2-is-best-in-class-cloth-animation-that-rivals-an-acclaimed-scene-from-the-last-of-us-2>
- GTA VI and Euphoria, speculation [unverified]: <https://beebom.com/gta-6-rage-engine-features-upgrades/>
- Patent US11620781B1, virtual character locomotion: <https://patents.google.com/patent/US11620781>; Kotaku on it:
  <https://kotaku.com/gta-6-patent-grand-theft-auto-1850972511>
- Patent application US20250095261A1, runtime retargeting: <https://patents.google.com/patent/US20250095261A1/en>; 80.lv:
  <https://80.lv/articles/behind-the-incredible-new-tech-and-systems-rockstar-built-to-make-gta-6-feel-alive/>
- Other Take-Two patents in fan lists, not locomotion: <https://patents.google.com/patent/US10395410B2/en>,
  <https://patents.google.com/patent/US11951384B2/en>, <https://patents.google.com/patent/US11684855B2/en>; the list,
  unverified: <https://mein-mmo.de/en/the-characters-in-gta-6-will-really-sweat-11-patents-with-which-rockstar-wants-to-stay-ahead-of-the-competition,1334011>

**Techniques**

- Rosen, "An Indie Approach to Procedural Animation", GDC 2014: <https://gdcvault.com/play/1020049/Animation-Bootcamp-An-Indie-Approach>;
  video: <https://gamedeveloper.com/design/video-an-indie-approach-to-procedural-animation>
- Rain World, GDC 2016: <https://gamedeveloper.com/art/video-animating-i-rain-world-i-and-its-many-squishy-stretchy-creatures>;
  <https://unity.com/blog/exploring-procedural-design-rain-world>
- SIMBICON: <https://www.cs.ubc.ca/~van/papers/Simbicon.htm>; generalised biped walking control:
  <https://www.cs.ubc.ca/~van/papers/2010-TOG-gbwc/index.html>
- Clavet, "Motion Matching and The Road to Next-Gen Animation", GDC 2016: <https://www.gdcvault.com/play/1022985/Motion-Matching-and-The-Road>
- Zadziuk, "Motion Matching, The Future of Games Animation… Today", GDC 2016: <https://www.gdcvault.com/play/1023115/>
- Motion matching in The Last of Us Part II, GDC 2021: <https://gdcvault.com/play/1027118/Motion-Matching-in-The-Last>
- O3DE motion matching (data sizes): <https://docs.o3de.org/blog/posts/blog-motionmatching/>
- Learned Motion Matching: <https://www.theorangeduck.com/media/uploads/other_stuff/Learned_Motion_Matching.pdf>,
  <https://www.ubisoft.com/en-us/studio/laforge/news/6xXL85Q3bF2vEj76xmnmIu/introducing-learned-motion-matching>;
  Holden's open-source motion matching: <https://github.com/orangeduck/Motion-Matching>
- PFNN: <http://theorangeduck.com/media/uploads/other_stuff/phasefunction.pdf>; MANN:
  <https://github.com/sebastianstarke/AI4Animation/blob/master/Media/SIGGRAPH_2018/Paper.pdf>; Neural State Machine:
  <https://github.com/sebastianstarke/AI4Animation/blob/master/Media/SIGGRAPH_Asia_2019/Paper.pdf>; DeepPhase:
  <https://i.cs.hku.hk/~taku/deepphase.pdf>
- DeepMimic: <https://arxiv.org/abs/1804.02717>; AMP: <https://arxiv.org/abs/2104.02180>; ASE:
  <https://arxiv.org/abs/2205.01906>
- Bollo, "Inertialization: High-Performance Animation Transitions in Gears of War", GDC 2018:
  <https://gdcvault.com/play/1025165/Inertialization-High-Performance-Animation-Transitions>; Holden:
  <https://theorangeduck.com/page/spring-roll-call>, <https://theorangeduck.com/page/dead-blending>
- Unreal Engine: Motion Matching <https://dev.epicgames.com/documentation/en-us/unreal-engine/motion-matching-in-unreal-engine>,
  5.4 release <https://www.unrealengine.com/blog/unreal-engine-5-4-is-now-available>, Game Animation Sample
  <https://www.unrealengine.com/blog/game-animation-sample>, pose warping
  <https://dev.epicgames.com/documentation/en-us/unreal-engine/pose-warping-in-unreal-engine>, Control Rig full-body IK
  <https://dev.epicgames.com/documentation/en-us/unreal-engine/control-rig-full-body-ik-in-unreal-engine>
- Unity Kinematica changelog: <https://docs.unity3d.com/Packages/com.unity.kinematica@0.8/changelog/CHANGELOG.html>
- Godot 4.6 IK: <https://godotengine.org/article/inverse-kinematics-returns-to-godot-4-6/>

**Data licences**

- 100STYLE: <https://www.ianxmason.com/100style/>
- CMU: <https://mocap.cs.cmu.edu/> (terms via <https://paperswithcode.com/dataset/cmu-motion-capture>)
- Mixamo: <https://helpx.adobe.com/en/creative-cloud/faq/mixamo-faq.html>,
  <https://wwwimages2.adobe.com/content/dam/cc/en/legal/servicetou/Mixamo-Addl-Terms-en_US-20210623.pdf>
- LaFAN1: <https://github.com/ubisoft/ubisoft-laforge-animation-dataset>; AI4Animation:
  <https://github.com/sebastianstarke/AI4Animation>

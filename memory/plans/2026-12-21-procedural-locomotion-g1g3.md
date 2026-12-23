# Plan: Procedural locomotion G1g.3: shoves, staggers, falls and get-up, aware of injury

**Status:** in progress
**Docs:** [Procedural animation proposal](../../docs/proposals/procedural-animation.md) (approved 2026-12-21;
Physical reactions (G1g.3) and its three scenarios), [Animation and skinning › Procedural locomotion](../../docs/animation/animation.md#procedural-locomotion-g1g),
[Physics joints and ragdolls › Ragdoll drives](../../docs/physics/physics-joints.md#ragdoll-drives-and-partial-simulation)
(G9.10c, ADR 0235, ADR 0311), [G1g.2 plan](2026-12-21-procedural-locomotion-g1g2.md); issue #313 (MOTH's knee hits)
**Started:** 2026-12-21

## Goal

A character walking on `ProceduralLocomotion3D` reacts to what happens to it instead of playing a clip. A shove makes
it stagger: its body is carried by the push, and its feet step towards where its weight would come to rest (the capture
point) until it is caught, then it walks on. A shove too big to catch makes it fall into a ragdoll; at rest it gets up
and walks again. Its upper body is an active ragdoll that follows the procedural pose and is knocked by the hit.
Reactions depend on its state: an injured leg braces less, so it staggers further towards that leg and falls at a
smaller shove, and a hit on a leg can make the gait limp on it. The owner chose this ahead of G1g.2 phases b to d and of
an ECS (2026-12-21): the look of the Rockstar games, reactive rather than canned.

## Not in scope

- G1g.2 phases b to d (steps and stairs, layers, crowds): after this plan.
- Euphoria-style balance control (SIMBICON, PD walking): the proposal keeps physics as a reaction layer.
- Partial simulation on `Ragdoll3D` node rigs (the robots) in phase a: they stagger and sway, but their upper body is
  not simulated. Phase b's fall uses `Ragdoll3D` for them.
- Grabbing a wound, bracing against walls, hands out when falling: a follow-up once the owner has seen phase c.
- An ECS: the owner, 2026-12-21: the node tree stays.

## Test rule

Engine 2.0 replaces Jitter2 with Jolt (the owner, 2026-12-21), so every G1g.3 test checks an outcome, not a pose or a
number tuned to the solver: "a foot steps towards the push", "it recovers within four steps", "both feet are never off the
ground at once", "a shove knocks it down", "it stands with both feet planted after getting up", "no visible pop" (the
checks' `spike`). No exact joint angles, body positions or tight tolerances. Pure math the engine owns (`Balance`) may be
tested exactly.

## Steps

Three phases, one PR each, stacked. Every phase passes the gates in `.agents/workflow.md`; render tests filtered while
developing, the full `just test-render` before each push.

### Phase a: active upper body, impulses and the capture-point stagger (PR 1)

- [x] a1. `ProceduralLocomotion3D.ApplyImpulse(impulse, position)` and `Mass` (kg, default 70). The horizontal part
  becomes a push velocity the node adds to the body's driven velocity (needs `DriveBody` and a `CharacterBody3D`). The
  push decays as a linear inverted pendulum would: with the capture offset (push / ω, ω = √(g / hip height)) inside the
  support of the planted feet, the support catches it (it decays at ω); outside, it carries on until a foot lands under
  it. Verified by: `GaitCoreTests`-style unit tests of the pure capture math (`Balance`: capture offset, support
  distance, decay) without nodes.
- [x] a2. Stagger steps: when the capture point is outside the support, the foot on the push's side steps (quickly,
  60 % of a normal step) to land at the capture point; a walking foot's landing moves by the capture offset; the
  planted-foot drag of G1g.1 (`KeepInReach`) becomes a step. Verified by: `ShoveCausesAStagger` (the proposal's
  scenario: 100 N·s on the chest from the side of a walking character: at least one step lands towards the capture
  point, it walks on within 2 s, it never leaves the ground or loses the walk), on the skeleton and on the node robot.
- [x] a3. Hit sway: the impulse's height above the hips kicks a damped spring on the spine, chest and head (bending away
  from the hit, back within about 0.6 s), added to the lean. Verified by: `ShoveSwaysTheUpperBody` (the chest leans
  away from the hit, peaks within 0.3 s, returns to within 2° by 1.5 s).
- [x] a4. Active upper body: `Simulator`, an optional `PhysicalBoneSimulator3D` on the skeleton. A hit starts the
  simulation of the physical bones of the spine, chest, neck, head and arms (the pelvis and legs stay the gait's), the
  impulse goes to the body nearest the hit, and the drives pull them to the procedural pose the node wrote. After
  `ReactionTime` (default 1 s) the simulation stops and the node takes those parts back through the inertializer, with
  no jump. Verified by: `ActiveUpperBodyTakesTheHitAndComesBack` (the struck body moves away from the hit, the
  simulation stops after the reaction time, and the recorded clip has no `spike`).
- [x] a5. 0 B: `ProceduralLocomotionAllocationTests` shoves its characters. Docs: the shove in
  `docs/animation/animation.md`, the proposal's build log, README/landing feature line.
  Built (a1–a5): the push is supported when its capture point is no further off the feet than the body itself (walking,
  the body is off its support between steps). The struck body takes 1.5× the body's speed change (2× folded the torso).
  Local drives alone let the test rig's spine sag 30° under gravity, so the chest needs a hold (`HoldStrength` 0.5 on its
  body, the simulator's at 1): documented on `Simulator`, set in the tests. The hand-back test checks spikes on the upper
  body only; a standing stagger step reached 1 516°/s at the hip once (the 1 500°/s check), left for phase c's tuning.
  `Simulator` can be set at run time (it re-binds).

### Phase b: falls and get-up (PR 2)

- [x] b1. Fall: a capture offset beyond what a step can reach (about a leg length from the support), or a lean past the
  style's limit, fades holds and drives to a passive ragdoll (the whole skeleton through `Simulator`, the robot through
  a `Ragdoll3D`); the node stops writing and fires `Fallen`. Verified by: `LargeShoveFalls` (400 N·s: `Fallen` fires,
  the ragdoll is on the ground within 2 s).
- [x] b2. Get-up clips, face up and face down, baked with `mfe anim` from pose scripts and shipped with the engine
  content (`Assets/Animation/getup.mfres`, checked by `mfe anim check`). Verified by: `mfe anim check` with no errors;
  contact sheets in the PR.
- [x] b3. Get-up: when the ragdoll rests, the node picks the clip by the chest's facing, aligns the body to the ragdoll,
  inertializes from the ragdoll's pose into the clip and from its last frame into the idle stance; `GotUp` fires.
  Verified by: `GetsUpFromFaceUpAndFaceDown` (ends standing in the idle pose, both feet planted, no `spike` in the
  recorded transition).

  Built (b1–b3), with changes: the fall is the capture point a leg's length outside the feet (no lean limit), and only
  with a `Simulator` (robots of nodes stagger but do not fall yet). The get-up is not a baked clip but `GetUpMotion`:
  canonical key poses (face down: push-up, hands and knees, kneel; face up: sit up, tuck, squat), eased, fitted to the
  ground each frame by the lowest part of the body. Canonical poses fit every mapped rig with no asset to import or
  ship, and the node already writes canonical poses; `mfe anim` clips stay possible later. Found on the way: the
  inertializer now blends the hips' rotation as one turn (lying, yaw and roll trade places near pitch ±90°); the
  ragdoll's bodies are nodes under the character body and move with it, so the get-up puts them back after moving the
  body under the hips; a limp ragdoll's hands keep twitching, so rest is the pelvis's alone, with a 4 s cap. Tests:
  `LargeShoveFalls`, `GetsUpFromFaceUpAndFaceDown` (standing and walking: it gets up the way it lies).

### Phase c: reactions that depend on injury, and the Demo (PR 3)

- [x] c1. `Injury` per leg (0 to 1; the `limp` style starts its hurt leg at 0.6): an injured standing leg braces less
  (the support shrinks on that side, the capture decays slower towards it), so the character staggers further towards
  the bad leg and falls at a smaller shove (the fall threshold scales down). Verified by: `InjuredCharacterStaggersTowardsTheBadLegAndFallsSooner`
  (a limping character shoved towards its hurt leg takes more stagger steps and travels further than a healthy one under
  the same shove, and falls at 250 N·s where the healthy one only staggers).
- [x] c2. A hit on a leg (`ApplyImpulse` at a point on the leg, or `Injure(foot, amount)`) adds injury; past 0.4 the
  gait switches to `limp` on that leg through the inertializer. Verified by: `LegHitStartsALimp` (no `spike`).
- [x] c3. The Demo's Procedural Walk: click a character to shove it from the camera's side (a leg click injures the leg);
  one character on the ramp. Verified by: Demo tests pass, `just demo-screenshots`; a recorded MP4 in the PR.
- [x] c4. Docs: the shipped G1g.3 part of the proposal moves into `docs/animation/animation.md` with "Changes from the
  proposal"; AGENTS.md, README, landing page. State changes in the PR: the G1g row gains G1g.3 done.

  Built (c1–c4), with changes: the injury that counts is the leg's on the side the push goes to (planted or not), and
  the fall became phase-independent (the capture offset over 0.9 of a leg's length from the body, scaled down by up to
  half for injury): judged against the planted feet, a walker pushed towards its swinging leg fell at 120 N·s, healthy
  or not. The test compares the two characters' fall thresholds over a sweep, not at 250 N·s. A leg hit is a hit below
  the hips, on the leg on its side. The Demo shoves by click (no camera-side rule beyond the click's ray) and has no
  character on the ramp. Phase a's leftover spike was two bugs: the gait measured the pushed body (heading and foot yaw
  swung towards the push) and the capture point jumped under a swinging foot; `StandingStaggerHasNoPop` covers both.

## Done when

- `ShoveCausesAStagger`, `LargeShoveFalls` and `GetsUpFromFaceUpAndFaceDown` (the proposal's scenarios) and this plan's
  `ShoveSwaysTheUpperBody`, `ActiveUpperBodyTakesTheHitAndComesBack`, `InjuredCharacterStaggersTowardsTheBadLegAndFallsSooner`
  and `LegHitStartsALimp` exist with those names and pass.
- A shove allocates nothing per frame (`ProceduralLocomotionAllocationTests`).
- All gates in `.agents/workflow.md` pass on each phase's PR.
- Three PRs are open or merged, each with a `## State changes` section; the last adds G1g.3 done to the G1g row.

## Open questions

- Does the stagger read as physical, or does it want a stumble pose (arms out, a crouch)? The owner, on the phase a
  video.
- Should a hit while already fallen (a ragdoll on the ground) delay the get-up? Assumed yes, by restarting the rest
  timer.

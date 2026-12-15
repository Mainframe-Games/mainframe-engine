---
summary: >-
  Proposal for #258, an open-ocean mode: an "Open ocean" section (G8c.10–G8c.12) in docs/design/future/water.md.
  Distance-stable normals and surf foam on a plain sea plane first, then Gerstner waves on an Ocean3D clipmap. Design
  only; awaiting owner review.
---

# 2026-12-15: Proposal, open-ocean water

Branch `feature/proposal-ocean-water`. Large work: proposal only, no code (`mf-propose`).

## What changed

- `docs/design/future/water.md`: a new "Open ocean" section (problem checked against the code, goals, non-goals, design
  in three phases, scenarios with test names, testing, human checklist, task list, open questions). The ocean non-goal
  and the header point to it.
- `docs/design/water.md` (Not yet) and `docs/README.md` (the proposals table) point to it.

## Decisions

- The ocean extends the existing water proposal rather than a new `future/ocean.md`, because G8c is still open (🚧).
- The phases put the issue's look first (G8c.10 changes the fragment shaders only, on Walkaway's existing plane) and
  displacement second (G8c.11, `Ocean3D`). The same 12-wave Gerstner sum gives the far normals in G8c.10 and the
  displacement in G8c.11, so no work is thrown away.
- No ADR yet. ADR 0298 is reserved to record the lifted non-goal (ADR 0149) once the owner accepts.

## Findings (from the code, for the issue)

- With `RefractionEnabled`, shore foam already comes from the scene copy's depth (`WaterScene.vk.frag`), not
  `Custom0`. On a sea it is hidden by the pond-sized `ShoreFoamDistance` (0.15 m) and by the foam threshold vanishing
  once the foam texture is mip-averaged.
- Without refraction, a mesh without `Custom0` has column 0, so the soft edge makes the whole surface transparent.
- `waterFoam`'s ribbon bank band puts foam along the X edges of any `PlaneMesh` (u = 0 or 1).
- `frame.clip.z` wraps every 3600 s (`Engine.ShaderTimeRolloverSeconds`). Wave frequencies must be rounded to whole
  turns per hour.
- The Non-goals' "the engine has no compute shaders" is stale since the compute API (#240).

## Dead ends

- None.

## Verified

- `just workflow-check`. No builds or render tests (docs only).

## State changes

- `docs/milestones.md` G8c row, status column: append "; open ocean (G8c.10–G8c.12, #258) proposed, awaiting review
  ⬜".

## Next

- Owner review of the open questions in the proposal. Then `mf-plan` for G8c.10.

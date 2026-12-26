# ADR 0454 — The mannequin is the standard humanoid

- **Date:** 2026-12-26
- **Status:** superseded by [ADR 0455](0455-the-scaffold-dummy-is-the-standard-humanoid.md)
- **Docs:** docs/tools/demo.md

## Context

The Demo's animation scenes showed the test character: tubes with a cylinder for a head, made to test skinning. Other scenes stand capsules in for people. Brogan chose a mannequin from concept art and wants it wherever the engine needs a humanoid.

## Decision

- **One humanoid for everything that is looked at:** demos, examples, pictures. It is 1.8 m tall, so it also shows scale.
- **There is a female one too**, with other shapes and pink joints, so that two people in a scene can be told apart. Same bones, same clips.
- **A script writes them** (`build/models/mannequin.py`), as the test character is written. A change is a diff, and nobody needs a modelling program.
- **It has the bones and clips of the test character**, at its own proportions. Clips, pose scripts and motion databases go from one to the other.
- **Rigid shells on ball joints, 6,000 to 7,000 triangles.** A shell follows one bone, so no elbow pinches. A shell ends in a round rim around its ball, because two coarse surfaces that nearly touch meet in a jagged line.
- **The test character stays for the tests.** They check its numbers and goldens, and nobody looks at it for its own sake.

## Consequences

- Skinned meshes have no generated levels of detail (ADR 0256), so a far mannequin costs as much as a near one.

# ADR 0455 — The scaffold dummy is the standard humanoid

- **Date:** 2026-12-27
- **Status:** accepted (supersedes ADR 0454)
- **Docs:** docs/tools/demo.md

## Context

The mannequin of ADR 0454 was in the Demo for a day when Brogan chose another character from new concept art: a figure built like a scaffold, with a round lattice head, dark inside, and eyes that glow. It says "engine" where the mannequin said "shop window".

## Decision

- **The dummy replaces both mannequins** wherever something is looked at: demos, examples, pictures. There is a cyan one and a female one in pink, so that two people in a scene can be told apart. What ADR 0454 says of one humanoid, 1.8 m, a script that writes it, and the bones and clips of the test character stays.
- **The lattice is drawn around a closed dark core.** The core hides the backs of the rods, so they have none. An open cage would show the rods of the far side and need twice the triangles.
- **One material, with a cell of a small texture for each colour.** A person is one draw instead of three. Every vertex is at the middle of its cell, so no filter mixes the colours.
- **Only the eyes shine; the joints have one plain colour**.
- **In 2D the dummies are pixel art**, drawn by `HeroArt` in few and large pixels: a lattice at that size is noise.

## Consequences

- A game that wants to texture the dummy gives it its own coordinates; those of the mannequin were a front view.
- Skinned meshes have no generated levels of detail (ADR 0256), so a far dummy costs as much as a near one.

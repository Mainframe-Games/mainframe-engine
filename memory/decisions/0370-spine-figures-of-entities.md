# ADR 0370 — Spine figures of entities

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/2d/spine-of-entities.md

## Context

A `SpineNode` loads its export, its atlas pages and a pipeline for itself, and is animated on the main thread. That is fine for a hero and not for a crowd. The Spine runtime keeps skeletons and animation states as objects, which components cannot hold.

## Decision

- **A `SpineFigure` plays the clip it names**, with the fields and events of an `Animator` (ADR 0356), so a system need not know which kind of character it moves. `ClipEvent` and `ClipFinished` are the same.
- **`SpineModel` has what is shared.** One folder is in memory once, with its textures, for all models and figures that name it, and is let go a while after the last figure.
- **The runtime's objects are open to games** through the resource `SpineFigures`. Tracks, constraints and attachments have no second API.
- **Two steps on the workers:** clips before `PostUpdate`, bones and vertices after the transforms. Between them a system can turn bones. The runtime shares only read-only data between skeletons.
- **One renderer.** `SpineAtlasTextures` is taken out of `SpineRenderer`: the pages and the pipeline. A node has one of its own.

## Alternatives

- **A Spine export as a `Rig` with clips**: Spine's constraints, meshes and draw order have no counterpart in ours. The engine-owned 2D skeleton (ADR 0184) is the way for that.
- **Tracks as components**: few games layer clips, and those need the mix settings of the runtime too.

## Consequences

- Figures are sorted by distance in each view, as entities have no order. Nodes are drawn in the order of the tree.
- `mfe scene upgrade` converts a `SpineNode`. The first animation of the export, which a node without an `Animation` plays, is written down.

# ADR 0306 — Unshadowed point and spot lights are clustered on the CPU

- **Date:** 2026-12-20
- **Status:** accepted
- **Docs:** docs/rendering/lighting.md (Clustered lights), memory/plans/2026-12-20-clustered-lights.md; issue #301
  (from Mainframe-Games/solarpunk-colonysim#28)

## Context

The lights UBO holds 16 point and 8 spot lights, and ADR 0217 keeps the ones nearest the camera. A city at night has
hundreds of small unshadowed lamps; with 200 omni lights of range 12 m over a plane only the 16 nearest lit it. Every UBO
light is also shaded for every pixel, wherever it reaches.

## Decision

- **Shadowed lights keep the UBO; unshadowed ones are clustered.** The UBO and the shadow planner take only lit lights
  with `CastsShadows` (ADR 0217's selection ranks those). Every lit point and spot light with `CastsShadows = false` is
  binned into the view's froxel clusters and never takes a UBO slot. This is the issue's smallest hook, and like Unreal,
  which keeps the lights it treats differently (there: directional) outside the grid.
- **A froxel grid of 16 × 9 × 24** (Doom 2016's, one more row for 16:9): NDC x and y split evenly, view depth split
  logarithmically.
- **Built on the CPU** (Persson's Avalanche build: per-slice sphere bounds, a counting sort into offset + count records
  and one 16-bit index list), into a storage buffer per frame slot and view at **set 0 binding 11**. No compute pass, no
  barrier, no new pipeline; the same code bins for every view and camera type, and it is unit-testable.
- **Lookup from the world position**: the buffer header carries the view-projection and depth row, so the shading
  functions (`shadeLightsBlinnPhong`, `shadeLightsPbr`, the water's glints) add the clustered lights without new
  parameters.

## Ruled out

- **GPU cluster building** (Unreal's compute light grid, Godot's rasterized proxies). Faster for tens of thousands of
  lights, but it needs a compute pass before the prepass, a barrier and an indirect light count; CPU binning of a few
  thousand small lights costs well under a millisecond.
- **Tiled forward (2D tiles with a depth range from the prepass).** Needs the depth prepass every frame (it is optional
  here) and fails on depth discontinuities; clusters do not depend on depth.
- **Clustering every point and spot light, shadowed ones included.** The shadow codes index UBO slots; moving casters
  would rework the shadow set for no gain at 4 point cubes and 8 spot tiles.
- **Z-binning with tile bitmasks** (Drobot, CoD 2017). Less memory, but the bitmask words per tile grow with the light
  count; the plain lists are simpler and fit the counts the issue asks for.

## Consequences

- Hundreds to thousands of unshadowed lights in view (2048 at most per view, 65 536 cluster entries), at a cost per pixel
  that grows with the lights reaching it. A world without unshadowed lights renders as before.
- A scene whose unshadowed lights used to sit in the UBO now shades them from the clusters: the same terms, summed in
  another order.
- Clustered lights cast no shadows and the volumetric fog does not see them. Past the limits the rest are dropped in
  list order, with one warning.
- About 270 KB of host-visible memory per frame slot and view that has clustered lights.

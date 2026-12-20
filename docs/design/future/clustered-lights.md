# Proposal: clustered lights for unshadowed omni and spot lights

**Status:** approved (pre-approved by the owner for issue #301; built on `claude/clustered-lights-b6179d`).
**Milestone:** none (engine issue #301, from Mainframe-Games/solarpunk-colonysim#28)

## Problem

The lights UBO holds 16 point and 8 spot lights (`limits.json`), and nearest-light selection (ADR 0217) keeps the
ones nearest the camera. A city at night has hundreds of small unshadowed lights: street lamps every 20 m along both
sides of each road, headlights, lit signs. With 200 omni lights of range 12 m over a plane, only the 16 nearest the
camera light the ground. Every UBO light is also shaded for every pixel, wherever it reaches.

## Goals

- Hundreds to thousands of unshadowed omni and spot lights, at a cost that grows with the lights on screen, not with
  the total: each pixel shades only the lights whose volume reaches its froxel.
- Shadowed lights keep the UBO path, its shadow maps and ADR 0217's selection, unchanged.
- 0 B per frame, no validation warnings, one new set-0 binding.

## Non-goals

- Shadows for clustered lights (they have none: that is what puts them in the clusters).
- Clustered decals or reflection probes (Doom's other cluster items).
- GPU cluster building. The CPU build is cheap at these counts and needs no compute pass or barrier.

## How other engines do it

- **Doom 2016** (idTech 6, Sousa and Geffroy, SIGGRAPH 2016; Courrèges' graphics study): clustered forward over a
  16 × 8 × 24 froxel grid, depth slices spaced logarithmically, one list per cluster of lights, decals and probes.
- **Avalanche / Just Cause 3** (Persson, "Practical Clustered Shading", SIGGRAPH 2013): the same froxel grid built on
  the CPU, a sphere's screen bounds computed per depth slice, an offset + count per cluster into one index list.
- **Unreal** (forward shading and translucency, `LightGridInjection.usf`): a compute pass culls local lights into a
  grid of 64-pixel cells × 32 log-spaced depth slices (`r.Forward.LightGridPixelSize`, `r.Forward.LightGridSizeZ`), at
  most 32 lights per cell (`r.Forward.MaxCulledLightsPerCell`); directional lights are outside the grid.
- **Godot 4 Forward+** (`ClusterBuilderRD`): rasterizes light proxy shapes on the GPU into per-tile bitmasks with depth
  ranges (512 clustered elements by default); shadowed and unshadowed lights share it.

Taken here: Doom's grid and log slicing, Persson's CPU build with per-slice sphere bounds, Unreal's split of the
lights that stay outside the grid (here: the shadowed ones, which keep the UBO and its shadow indices).

## Design

- `LightEnvironment.SelectLights` and the UBO take only lit lights with `CastsShadows` (ADR 0217 unchanged for them).
  Every lit point and spot light with `CastsShadows = false` and `Range > 0` is clustered instead.
- `LightClusters` (`Src/Lighting/`, CPU, allocation-free after warm-up) bins the clustered lights of a view into a
  16 × 9 × 24 froxel grid: x and y split the view's NDC evenly, z splits view depth logarithmically between the near
  and far planes. A light's bounding sphere (a spot light's cone sphere) is bounded per depth slice by projecting the
  corners of the slice's box with the view's (jittered) projection, so ortho and perspective cameras work alike. A
  counting sort writes an offset + count per cluster and one 16-bit index list.
- The result goes into one storage buffer per frame slot and view (allocated the first time a view has clustered
  lights) at **set 0 binding 11** (`clusterData` in `include/light_clusters.slang`), read as a `ByteAddressBuffer`: a
  header (view-projection, depth row, log-slice scale and bias, light count), up to 2048 lights of 64 bytes (the
  `SpotLight` layout; `outerPad.y` = 1 for a spot light), the cluster records and the index list. Views without
  clustered lights bind a 128-byte zero header.
- The shaders find a fragment's cluster from its world position (the header's view-projection and depth row), so
  `shadeLightsBlinnPhong`, `shadeLightsPbr` and the water's light loop add the clustered lights without new
  parameters, with the UBO path's attenuation and cone (`calcPoint`/`calcSpot`, `pbrLight`).
- Limits in `limits.json`: `MAX_CLUSTERED_LIGHTS` 2048 (visible ones per view), `CLUSTER_GRID_X/Y/Z` 16/9/24,
  `MAX_CLUSTER_ITEMS` 65536. Over a limit the rest are dropped with one warning.

## Scenarios

- **Given** 200 omni lights of range 12 m with `CastsShadows = false` in a grid over a plane, **when** the camera
  looks over the plane, **then** every lamp in view lights the ground, and none outside view costs a cluster item.
- **Given** a mix of shadowed and unshadowed lights, **when** a frame renders, **then** the UBO holds the shadowed
  ones (nearest first past 16/8) with their shadow maps, and the clusters hold the unshadowed ones.
- **Given** a light whose sphere covers a froxel, **when** binning, **then** that cluster lists it (conservative), and
  a light entirely behind the camera or beyond the far plane is in no cluster.
- **Given** a world with no unshadowed lights, **when** it renders, **then** the frame is the one before (the header's
  light count is 0).
- **Given** a steady scene, **when** the clusters are built each frame, **then** no managed memory is allocated.

## Risks

- A set-0 binding is shared with every scene pipeline; other work in flight also adds bindings (11 is taken here).
- CPU cost per view: about 8 projections per light per depth slice it covers; fine for thousands of small lights.

# ADR 0449 — Surf is simulated in the engine, on the terrain under it

- **Date:** 2026-12-26
- **Status:** accepted
- **Docs:** docs/worlds/surf.md, docs/proposals/beach-simulation-demo.md#water-in-the-engine-b5

## Context

The simulated water of `Examples/Beach` (#668 to #670) is wanted by two games: the Forest's large world, which has a coast, and the colony sim. ADR 0290 takes a system over when a second game needs it.

## Decision

- **A component, `Surf`, with its ground from the `Terrain`.** Its entity says where the sea is by its rotation. The kernels work in the patch's own axes, so nothing in them knows about the world.
- **`SurfWater` is public beneath it.** It takes heights instead of a terrain and shows its buffers. What floats, sand that moves and tracks stay in the example as passes of a game: they are what a game wants its own way, and the
  buffers are enough for them.
- **The shaders are surface shaders and kernels of the engine in `Assets/Surf`**, built by `mf-shaders` like a game's, not engine shaders in `Assets/Shaders`. They need nothing that a game's cannot do, and a game can copy them to change the look.
  What other kernels import lies in `include/mainframe`: `shallow_water`, `sea_waves` and `noise`.
- **The wet edge is rounded in a pass of its own**, not by taps in the ground's shader: once by cell instead of 13 times by pixel.
- **An `Ocean` draws the simulated water itself** (B5b). The plan was a hole in the ocean with the look of `surf.slang` in it. Two looks would have to agree at the seam in colour, ripples, reflections and level of detail, in any light. So the
  ocean's shaders read the cells and keep one look. They come as one buffer: the water-scene fragment stage already has the 16 sampled images that MoltenVK allows.
- **The patch that follows the camera copies its cells** (B5c) instead of wrapping them around: two more passes in the frames of a move, a few a second at most, and every kernel, also those of games, keeps its plain index.
- **Layers of a terrain say how much water they hold** (B5d, `TerrainLayer.Porosity`). The terrain's shader reads the same buffer as the ocean, a storage buffer in its set 2, for its fragment stage has 15 of 16 sampled images in use.

## Consequences

- The ground is read once. Digging at a shore needs a way to send changed cells, which comes when a game digs there.
- Without an `Ocean`, the waves reach the look through global shader parameters, so a world has one set of them.
- An `Ocean` draws one `Surf`. A coast has one that follows the camera, not several.

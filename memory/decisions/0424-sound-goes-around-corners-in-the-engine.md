# ADR 0424 — Sound goes around corners in the engine, not in Steam Audio

- **Date:** 2026-12-25
- **Status:** accepted
- **Docs:** docs/audio/audio.md#sounds-around-corners

## Context

#404 has sounds in the next room come through the doorway, with Steam Audio's pathing. That needs probes all over a level, baked paths between them in a file for each level, a bake after every change of the level, and an effect of its own for each voice.
It also needs the package, which most games will not have (ADR 0422).

## Decision

- **The engine finds the ways itself,** on the thread that works out the reverb (ADR 0423), from the same triangles. `SoundPaths` floods a grid of 0.5 m cells outwards from the listener, 64 m wide and 12 m high, and each cell learns the last corner on its shortest
  way (lazy Theta*). One flood does for all sounds: about 45 ms, up to ten times a second while the listener moves, and only while there are sounds behind walls.
- **A wall is a crossing of the line between the middles of two cells,** not a filled cell. So thin walls have no holes, and a doorway of a metre is open however it lies on the grid.
- **The louder of two wins:** through the wall (ADR 0416), or around it. Around, the longer way and each turn take something from it, -8 dB and two octaves for 90°. It is then heard from the first corner, by panning or a spatializer.
- **Kinematic bodies count,** so that a door shuts.
- **It is on where a game has occluder layers.** `AudioServer.AroundCorners` turns it off.

## Ruled out

- **Steam Audio's pathing:** it has more than one way at once, and frequencies that bend by theory. It is not worth a bake and a second place for walls.
- **The navigation mesh:** it is where walkers go, and not every game has one. Sound goes through windows and over fences.

## Consequences

- Gaps of less than half a metre may be missed, and so are ways that leave the grid.
- `mfe audio bake` is not needed, as nothing is baked.

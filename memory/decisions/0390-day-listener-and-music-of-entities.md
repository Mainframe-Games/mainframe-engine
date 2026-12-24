# ADR 0390 — Day and night, the listener and adaptive music are components that the engine runs

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/rendering/lights-of-entities.md#day-and-night, docs/audio/audio.md#the-listener-as-an-entity, docs/audio/adaptive-music.md#music-as-an-entity

## Context

`DayNightCycle`, `AudioListener3D` and `AdaptiveMusicPlayer` were the last nodes of the Demo without a counterpart, besides its own types. There is one of each in a game, so speed is not the matter: what counts is that scenes convert and that the rules stay the nodes'.

## Decision

- **`DayCycle` is a component, not a world resource.** A scene has it, a prefab can bring it, and the converter needs no special place for it. It names its sun and moon as entities, so they keep settings of their own.
- **The node runs on the component.** `DayNightCycle` holds a `DayCycle` and copies the outcome to its lights. The sun's path, the colours and the steps exist once.
- **The engine makes the sun the first directional light.** For nodes the order in the tree decides, with a warning when it is wrong. The order of entities in chunks is nothing a game can steer.
- **`DayAmbient` is a setting.** The node reads the ambient energy when it is ready, which an entity has no moment for: a scene that is saved at night would read the night's.
- **A probe says `FollowsSun`** and does not name a cycle, as a world has one.
- **The listener has a `Priority`**, as `CameraView` has. Making one current in place of another would be a write to both.
- **`MusicPlayer` holds what a scene sets, `MusicPlayers` the live instance.** Parameters, quantized transitions and stingers are calls that depend on the clock of the music, and `AdaptiveMusicInstance` has them. Copying them into the component would make commands of fields. `Playing` works as in `AudioEmitter3D`.
- **Followers of paths have `FixedStep`** for the nodes' `ProcessCallback`, with systems in both schedules.

## Alternatives

- **Systems that games add:** they would have to know the order: the sun before transforms, the listener after them. These run without being asked, as emitters do.
- **One `MusicPlayer` resource per world:** two pieces that overlap, such as a boss theme over a level's, are common.

## Consequences

- A second `DayCycle` moves its lights too, but only the first one's sun is the sky's.
- A `LightProbeVolume` does not relight by a `DayCycle`: it is a node, and follows a `DayNightCycle`.
- The editor link's list of music shows nodes' players only.

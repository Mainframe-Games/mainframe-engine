# Audio

Games play sound through Godot-style nodes (`AudioPlayer`, its 2D and 3D versions, and a listener) that send commands
to the engine's `AudioServer`. The server owns the output device, a bus mixer (Master, Music, SFX, UI and Voice by
default), pooled voices and the audio thread. Short sounds are decoded to memory and long ones stream from disk.
Music can adapt to gameplay: layers, sections and stingers driven by game parameters.

## Pages

| Page | What it covers |
|---|---|
| [Audio](audio.md) | `AudioServer`, buses and effects, audio nodes, positional sound, streaming, decoders and placeholder sounds from `mfe sfx` |
| [Adaptive music](adaptive-music.md) | `AdaptiveMusicPlayer`: layers, sections, transitions and stingers that follow game parameters |
| [Granular sounds](granular.md) | `GranularSound`: wind, fire and other textures cut from short recordings while they play, moved by parameters of the game |

## Planned

Proposals for work that is not built yet, or that records how a shipped feature was designed.

- [Remove ZzFX](../proposals/remove-zzfx.md): how recorded sounds and `mfe` placeholders replaced the built-in synth
- [Audio 2.0](../proposals/audio-2.md): virtual voices, occlusion, Steam Audio acoustics and procedural sound
- [Studio](../proposals/studio-package.md): the music editor (DAW) as an opt-in `MainframeEngine.Studio` package

## Related

- [Gameplay recording](../tools/recording.md): capturing the game's audio with its video

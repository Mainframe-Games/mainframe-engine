# Audio

Games play sound with components on entities (`AudioEmitter`, its 2D and 3D versions, and an `AudioListener`), which the
engine's `AudioServer` reads each frame. The server owns the output device, a bus mixer (Master, Music, SFX, UI and Voice by
default), pooled voices and the audio thread. Short sounds are decoded to memory and long ones stream from disk.
Music can adapt to gameplay: layers, sections and stingers driven by game parameters. Studio, an optional package, writes that music inside the running game.

## Pages

| Page | What it covers |
|---|---|
| [Audio](audio.md) | `AudioServer`, buses and effects, emitters, positional sound, streaming, decoders and placeholder sounds from `mfe sfx` |
| [Adaptive music](adaptive-music.md) | `MusicPlayer`: layers, sections, transitions and stingers that follow game parameters |
| [Granular sounds](granular.md) | `GranularSound`: wind, fire and other textures cut from short recordings while they play, moved by parameters of the game |
| [Impact sounds](impacts.md) | `ImpactSound`: hits on wood, metal, glass and others, made for each hit from its force, the size of the object and where it is hit; scraping and rolling; footsteps |
| [Steam Audio](steam-audio.md) | `MainframeEngine.SteamAudio`, a package of its own: sounds in 3D for headphones |
| [Studio](studio.md) | `MainframeEngine.Studio`: songs (`.mfsong`), their engine, rendering and baking |
| [Studio's window](daw.md) | the music editor: opening it, keys, and how it is built |
| [Songs from the command line](studio-cli.md) | `mfe music`: list, describe, edit, check, render and bake songs without a window |
| [Studio: the synth](studio-synth.md) | the wavetable synth of the songs |
| [Studio: the effects](studio-effects.md) | the built-in effects of the songs |
| [Studio: VST3 plugins](studio-plugins.md) | the computer's VST3 instruments and effects in songs |

## Planned

Proposals for work that is not built yet, or that records how a shipped feature was designed.

- [Remove ZzFX](../proposals/remove-zzfx.md): how recorded sounds and `mfe` placeholders replaced the built-in synth
- [Audio 2.0](../proposals/audio-2.md): the plan behind virtual voices, occlusion, Steam Audio acoustics and procedural sound
- [Studio](../proposals/studio-package.md): how Studio, the music editor, was designed

## Related

- [Gameplay recording](../tools/recording.md): capturing the game's audio with its video

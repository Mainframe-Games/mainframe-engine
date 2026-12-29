# Studio for Mainframe Engine

The music editor of [Mainframe Engine](https://engine.mainframe.games/), inside your game: tracks, a piano roll, a mixer, a wavetable synth, effects, and music that follows the game.

```xml
<PackageReference Include="MainframeEngine.Studio" Version="$(MainframeEngineVersion)" />
```

Add it to the project of your game's executable, or run `.mainframe/mfe add studio`. Use the same version as the engine's. Then:

```bash
.mainframe/mfe music open            # the window, with the project's songs
.mainframe/mfe music help            # songs without a window: describe, edit, check, render, bake
```

Only Debug builds of the game carry Studio. Releases have none of it, and no songs (`.mfsong`): they play the files that Studio renders and bakes.

MIT licence. The helper `mfplughost` contains libogg and libvorbis (BSD), RtMidi and the VST 3 SDK (MIT): `THIRD_PARTY_NOTICES.md` in the package.
VST is a trademark of Steinberg Media Technologies GmbH.

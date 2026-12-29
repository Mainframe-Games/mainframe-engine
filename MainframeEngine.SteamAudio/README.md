# Steam Audio for Mainframe Engine

Places the sounds of a [Mainframe Engine](https://engine.mainframe.games/) game in 3D for headphones, with Valve's
[Steam Audio](https://valvesoftware.github.io/steam-audio/): above, below, ahead and behind, not only left and right. And gives them the reverb of the room, tunnel or field where the player is.

```csharp
using MainframeEngine;
using MainframeEngine.SteamAudio;

var audio = game.Tree.Servers.Get<AudioServer>()!; // in the setup of GameHost.Run
audio.Spatializer = new SteamAudioSpatializer();
audio.Acoustics = new SteamAudioAcoustics();
```

Use the same version as the engine's. The library is for Windows, Linux and macOS (x64, and arm64 on macOS), and adds 25 to 53 MB to a game.
Steam Audio is © Valve Corporation, under the Apache License 2.0; its licence and those of what it contains are in `licenses/`, and go into the credits of your game.

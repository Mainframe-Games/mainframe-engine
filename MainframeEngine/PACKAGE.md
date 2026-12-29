# Mainframe Engine

A modular C# game engine on Vulkan: entities, components and parallel systems with source-generated serialization,
PBR materials, cascaded shadows, RmlUi game UI, Jolt/Box2D physics, SoundFlow audio, multiplayer, gettext localization and Spine
animation.

This package is everything a game needs to build and run, with no engine checkout:

- `MainframeEngine.dll` (and the bundled `spine-csharp.dll`)
- the source generator for `[System]` methods and `[Export]` and `[Replicated]` members
- the native libraries for `win-x64`, `linux-x64` and `osx-arm64`/`osx-x64`, Valve's `steam_api` included
- Steam integration over Facepunch.Steamworks (bundled), which starts when the Steam client runs, Apple Silicon too
- the engine content (compiled shaders, UI widgets, fonts), which is copied into your app's `Assets/` folder
- build integration: `.po` → `.mo` localization, the `DEMO` define from `project.mfproj`, and macOS development app bundles
- player builds: `tools/mf-export`, the exporter for games (see below)
- surface shaders: `tools/mf-shaders` and the engine's Slang modules (`import mainframe.spatial;`), run through the
  `MainframeShaders` target (see below)

**Requirements:** .NET 11, plus a GPU with Vulkan 1.2 or newer (MoltenVK is included on macOS).

## Start a game

The quickest way is the `mfgame` template: a game library, a desktop project and `project.mfproj` that reference this
package.

```bash
dotnet new install MainframeEngine.Templates
dotnet new mfgame -n MyGame
dotnet run --project MyGame/MyGame.Desktop
```

To add the engine to an existing project:

```bash
dotnet add package MainframeEngine
```

```csharp
using MainframeEngine;
using MainframeEngine.Ecs;

// Reads project.mfproj next to the app (window, input map) and runs the game; the setup adds systems and entities.
return GameHost.Run(args, static game =>
{
    MySystems.AddSystems(game.Schedules);
    game.World.Spawn(new LocalTransform(new(0f, 2f, 6f)), new CameraView());
}, typeof(MySystems).Assembly);
```

`MySystems` stands for your own class with `[System]` methods. The game does not start without a `project.mfproj`: copy it and
your `Assets/` to the output folder, as the template's desktop project does.

## Surface shaders

Your own shaders are Slang surface shaders: `.slang` files under `Assets/` that start with `import mainframe.spatial;` (3D
meshes) or `import mainframe.canvas;` (2D items); the engine generates every pass around their `vertex()` and
`fragment()`. Their SPIR-V is built ahead of time and committed next to them:

```bash
dotnet msbuild MyGame.Desktop -restore -t:MainframeShaders                                   # build stale ones (needs slangc)
dotnet msbuild MyGame.Desktop -restore -t:MainframeShaders -p:MainframeShadersCommand=check  # fail on stale ones
```

slangc comes with the Vulkan SDK or a Slang release. Every build copies the engine's modules to `.mainframe/shaders/include`
for the shader-slang VS Code extension (`slang.additionalSearchPaths`).

## Player builds

Player builds come from [export presets](https://engine.mainframe.games/docs/export/game-export/) in `project.mfproj`. The package
ships `mf-export`; `MainframeExportTool` gives its path:

```bash
mf_export="$(dotnet msbuild MyGame.Desktop -getProperty:MainframeExportTool)"
dotnet "$mf_export" --project . --preset "Windows"   # or --all, --list
dotnet "$mf_export" MyGame.Desktop/MyGame.Desktop.csproj osx-arm64 builds   # without a preset (the old package-game form)
```

It makes `<Exe>-<version>-osx-arm64.zip` (a signed `.app`), `-win-x64.zip` or `-linux-x64.tar.gz`, with only that
platform's natives. macOS presets sign (ad hoc, or a Developer ID) and notarize; they need a Mac.

## Links

- [Website](https://engine.mainframe.games/) and [documentation](https://engine.mainframe.games/docs/)
- [Source and releases](https://github.com/Mainframe-Games/mainframe-engine)

## Licence

The engine is MIT. The third-party code in this package keeps its own licences, which are in `THIRD_PARTY_NOTICES.md`. Two of
them are not open source licences:

- **Spine Runtimes** (`spine-csharp.dll`): the Spine Runtimes License. Whoever uses Spine in a product needs their own
  [Spine Editor licence](https://esotericsoftware.com/spine-purchase).
- **Valve's `steam_api`**: the Steamworks SDK Access Agreement.

Builds and exports of a game have the notices as `THIRD_PARTY_NOTICES.MainframeEngine.md`: leave the file with the game. FreeType
also asks for a line in the credits, which `Assets/UI/credits.rml` has.

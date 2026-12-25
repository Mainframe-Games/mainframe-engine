# Distribution via NuGet — how games consume the engine

Games reference the engine as the **`MainframeEngine` NuGet package** (nuget.org), with no checkout of this repo
and no editor needed; **`MainframeEngine.Templates`** (same version) provides `dotnet new mfgame`, and **`MainframeEngine.SteamAudio`** (same version) adds
[Steam Audio](../audio/steam-audio.md) to a game that wants it, **`MainframeEngine.Studio`** (same version) the music editor to its Debug builds ([Studio](#studio)). All four are owned by the
[Mainframe-Games](https://www.nuget.org/profiles/Mainframe-Games) organization on nuget.org. The editor is a separate, optional download whose New Project creates package-based games
at its own version. Project references into a checkout remain for working on the engine itself
(`dotnet new mfgame --engine-source project`). Decision: [ADR 0188](../../memory/decisions/0188-engine-nuget-package.md).

```bash
dotnet add package MainframeEngine          # any .NET 11 project
dotnet new install MainframeEngine.Templates  # or the template: a whole game project
dotnet new mfgame -n MyGame                   # references MainframeEngine of the template's version
```

## The package

The engine is more than a DLL: it has per-platform natives, engine content (compiled shaders, UI, fonts), a Roslyn
source generator that game code must run, and build steps. The package carries all of it:

| Path | Contents | How a game gets it |
|---|---|---|
| `lib/net11.0/` | `MainframeEngine.dll` + `.xml` docs; `spine-csharp.dll` (the vendored Spine runtime, no package of its own) | compile + run references |
| `runtimes/<rid>/native/` | `mfrmlui`, `mfsvg`, `mfmeshopt`, `enet` and Valve's `steam_api` (vendored, [Steamworks → Natives](../networking/steamworks.md#natives)) for `win-x64`, `linux-x64`, `osx-arm64`, `osx-x64` (the same universal files: NuGet does not pick osx-x64 assets for arm64) | NuGet runtime assets: listed in the app's `deps.json` for RID-less `dotnet run/test`, copied for `dotnet publish -r <rid>` |
| `analyzers/dotnet/cs/` | `MainframeEngine.Generators.dll` | runs on every project that references the package: `[Component]`, `[System]`, `[Export]`, `[Replicated]` |
| `mainframe/Assets/**` | exactly what the engine project copies to `<output>/Content` in a checkout build: `.spv` shaders (not the `.slang` sources), UI widgets, fonts, trees, brand | `buildTransitive/MainframeEngine.targets` copies it to the app's `Assets/` (build and publish) |
| `mainframe/steamworks/{win64,posix}/` | `MainframeEngine.Steamworks.dll` (the shim) + `Facepunch.Steamworks.Win64.dll` / `.Posix.dll`: two builds of one assembly, so neither is in `lib/` ([Steamworks → Layers](../networking/steamworks.md#layers)) | `buildTransitive/MainframeEngine.targets` copies them to the app's `steamworks/` like Content (a build with a RID gets only that platform's folder); the engine's `SteamworksLoader` loads this OS's |
| `tools/mf-l10n/` | `mf-l10n` (managed files + runtimeconfig; no `deps.json`, so the host loads the folder's assemblies and none of the natives it never calls) | `Localization.targets` compiles `Assets/locale/**/*.po` to `.mo` with it |
| `tools/mf-export/` | `mf-export`, the player-build exporter the editor's File › Export runs too ([Game export](game-export.md)): managed files + runtimeconfig, like `mf-l10n` | `MainframeExportTool` (set by `MainframeGame.props`) names its `.dll` ([Player builds](#player-builds)) |
| `tools/mf-shaders/` | `mf-shaders`, the surface-shader builder ([Shaders → Surface shaders](../shaders/shaders.md#surface-shaders)): managed files + runtimeconfig, like `mf-l10n` | `MainframeShadersTool` (set by `MainframeGame.props`) names its `.dll`; the `MainframeShaders` target runs it ([Surface shaders](#surface-shaders)) |
| `tools/mfe/` | [`mfe`](../tools/README.md), the command-line tool, like `mf-l10n` | every build of the game's executable writes `.mainframe/mfe` and `mfe.cmd` next to `project.mfproj`, which start it ([The command-line tool](#the-command-line-tool)) |
| `mainframe/devtools/` | `MainframeEngine.DevTools.dll`, the [debug server](../tools/debug-link.md) | `MainframeGame.props` references it from the game's executable in Debug builds, never in an export |
| `mainframe/shaders/include/**` | the engine's `Assets/Shaders/include/**/*.slang`: the `mainframe.*` modules game shaders import and the includes their generated passes use | `MainframeShaderInclude` (set by `MainframeGame.props`); every build of the game's executable copies it to `.mainframe/shaders/include/` for editors |
| `buildTransitive/` | `MainframeEngine.props` (imports `MainframeGame.props`), `MainframeEngine.targets`, `Localization.targets`, `macos/` (the dev `.app` bundle, and `BundleAppHost.targets`: the apphost of a packaged `.app`, [Release → macOS bundle layout](release.md#macos-bundle-layout)) | imported by every project that references the package, directly or through a game library |
| `README.md`, `icon.png` | the nuget.org page ([`MainframeEngine/PACKAGE.md`](../../MainframeEngine/PACKAGE.md)) and the logo | — |

Dependencies (Silk.NET, SoundFlow, Box2D.NET, GetText.NET, NVorbis, StbImageSharp, ENet-CSharp without its
natives and build files) are ordinary package dependencies with the versions from `Directory.Packages.props`; exact pins
(`[1.4.1]`) stay exact. Facepunch.Steamworks is not a dependency: it is vendored, and the package carries it in
`mainframe/steamworks/`.

### Studio

`MainframeEngine.Studio` is packed by `MainframeEngine.Studio.Daw.csproj` and has no `lib/` and no `runtimes/`: NuGet would put those into every build, Release too. Instead:

| Path | Contents |
|---|---|
| `mainframe/studio/` | `MainframeEngine.Studio.dll` (songs, synth, rendering) and `MainframeEngine.Studio.Daw.dll` ([the window](../audio/daw.md)) |
| `mainframe/studio/<rid>/` | the helper `mfplughost` |
| `buildTransitive/MainframeEngine.Studio.targets` | references the assemblies and copies this platform's helper in Debug builds of the game's executable, under the conditions of `mainframe/devtools/`. Sets `MainframePluginHost`, which `.mainframe/mfe` passes on, so that `mfe music` can write `.ogg` files |

It depends on `MainframeEngine` of its own version. `dotnet new mfgame --studio` and `mfe add studio` add it ([Adding Studio to a game](../audio/daw.md#adding-studio-to-a-game), [ADR 0429](../../memory/decisions/0429-studio-package.md)).

### Assets and natives: the same layout as a checkout

Engine content lands in the **same `Assets/` folder** as the game's, exactly where a checkout build puts it, so
`ContentPaths` and every engine path work unchanged. The package's targets only copy into **app projects**
(Exe/WinExe, `IsTestProject`, or `MainframeEngineCopyContent=true`; `false` turns it off). A game library needs no
engine content, and the desktop project that references it would otherwise receive it twice.

The `mainframe/Content` list is not maintained by hand. The engine's pack target (`_MainframePackContent`) takes this
project's copy-to-output items whose target path is under `Assets/`, the same items a project reference copies, minus
`.pot` sources. A new engine content file therefore ships in the package automatically.

Natives need no targets. A checkout build copies them flat because project references cannot express RID-specific
assets; for a package, NuGet's `runtimes/` handling does the job (`SilkNativeResolver` and `ModelImporter` probe
`runtimes/<rid>/native` as well).

### Build integration

The checkout's game-facing build files are packed unchanged, so package and checkout games build the same way:

- **`MainframeGame.props`**, which checkout games import from their `Directory.Build.props`, provides the `DEMO` define
  and `AssemblyMetadata` from `"isDemo"`, the app name and icon from `project.mfproj`, the macOS development `.app`
  bundle, `CopyLocalLockFileAssemblies`, and the `_MainframeExcludeEditorOnlyContent` target, which keeps the
  editor-only `Assets/Video` folder (video mode's media, ADR 0241) and songs (`.mfsong`, ADR 0429) out of the game's `Assets/**` copy, so builds,
  publishes and exports never contain it. All of it is inert without a `project.mfproj` above the project. It also
  sets `MainframeExportTool`: the package's `tools/mf-export/mf-export.dll`, or the checkout's `mf-export` project, and
  `MainframeShadersTool` and `MainframeShaderInclude` the same way for surface shaders.
- **`Localization.targets`** sees `MfL10nPath` already set (to `tools/mf-l10n`), so it skips the `mf-l10n` project
  reference it uses in a checkout. Same `LocaleContentRoot`, same fallback to committed `.mo` files.

### Surface shaders

A package game builds and checks its Slang surface shaders (ADR 0237) with the package's `mf-shaders` and include
folder, through a target `MainframeGame.props` defines, so neither path is hard-coded:

```bash
dotnet msbuild MyGame.Desktop -restore -t:MainframeShaders                                   # build stale ones (needs slangc)
dotnet msbuild MyGame.Desktop -restore -t:MainframeShaders -p:MainframeShadersCommand=check  # fail on stale ones (no slangc)
```

`-restore` is needed: the target comes from the package's `buildTransitive/MainframeGame.props`, which MSBuild imports
through `obj/*.nuget.g.props`, and `dotnet msbuild` does not restore on its own. Without it a fresh clone, or a tree with
no `obj/`, fails with MSB4057 ("The target "MainframeShaders" does not exist"). The template smoke runs the check on a
tree that was never built (issue #244).

Both run over the `Assets` folder next to `project.mfproj`. slangc does not ship: building needs the Vulkan SDK or a
Slang release on `PATH` (`SurfaceShaderBuild.MinimumSlangcVersion`), checking needs nothing. Every build of the game's
executable copies the include folder to `.mainframe/shaders/include/` (git-ignored) next to `project.mfproj`, a path that
does not move with the engine version: the template's `.vscode/settings.json` points the shader-slang extension there.
Checkout games get the same target and copy, from the checkout. The template's `Assets/Shaders/example.slang` comes with
its SPIR-V, so a new game builds without slangc; `just shaders-check` keeps it current.

### Player builds

A package game makes the same player builds as a checkout game ([Release → Games](release.md#games),
[Game export](game-export.md)), from the export presets in its `project.mfproj`, with the `mf-export` the package ships.
`MainframeExportTool` gives its path, so nothing hard-codes the package cache:

```bash
mf_export="$(dotnet msbuild MyGame.Desktop -getProperty:MainframeExportTool)"
dotnet "$mf_export" --project . --preset "Windows"     # or --all, --list
dotnet "$mf_export" MyGame.Desktop/MyGame.Desktop.csproj osx-arm64 builds   # no preset: the old package-game.sh form
```

The archives are `<Exe>-<version>-osx-arm64.zip` (the `.app`; macOS presets need a Mac), `-win-x64.zip` and
`-linux-x64.tar.gz`, with this RID's natives (Valve's `steam_api` included) and `steamworks/` folder.

### The command-line tool

A game has the `mfe` of the engine version it is built with, and nothing to install:

```bash
dotnet build                # writes .mainframe/mfe, and mfe.cmd for Windows
.mainframe/mfe run
.mainframe/mfe test
```

The starter names the tool in the package cache, or for a checkout game the project in the checkout. It is git-ignored and written again by each build, so it follows an engine update.
`MainframeCliTool` has the path too. `mfe anim render` does not work from the package, which has no natives for the tool; it needs an engine checkout.

The template's `AGENTS.md` tells coding agents (and people) how to use it, and the skill `verify-game` how to fix a bug with it ([ADR 0435](../../memory/decisions/0435-a-new-game-knows-how-to-check-itself.md)).

### Packing

`build/pack-nuget.sh [version] [out]` (`just pack`) packs both packages at one version in four steps (the engine's pack also checks [API compatibility](#api-compatibility)):

1. It builds `mf-l10n`, `mf-export`, `mf-shaders`, `mfe` and `MainframeEngine.DevTools`. Those projects reference the engine, so the engine's own pack
   cannot build them: the reference would wait on the project instance that is packing.
2. It runs `dotnet pack MainframeEngine -c Release -p:Version=…`.
3. It runs `dotnet pack MainframeEngine.Templates` at the same version. The packed `template.json` defaults
   `EngineVersion` to that version (`_MainframeStampTemplateVersion`; the source keeps `0.0.0-dev`). A template installed
   from `MainframeEngine.Templates` X.Y.Z therefore creates games on `MainframeEngine` X.Y.Z with no options.
4. It unzips both packages and fails if any file in them is a Git LFS pointer (starts with
   `version https://git-lfs.github.com/spec/v1`). A checkout without a path's LFS objects packs the pointer in place of
   the file: `publish.yml`'s `package` job pulls LFS only for `MainframeEngine/**`, `Templates/**` and
   `docs/images/brand/**`, and 1.1.6 shipped the template's `Assets/icon.png` as a pointer before `Templates/**` was in
   that list (#168), so new games crashed loading their window icon.

In the engine csproj:

- `IsPackable` is false in `Directory.Build.props`; only the engine and `MainframeEngine.Templates` opt in.
- The spine-csharp project reference is `PrivateAssets="all"` only while packing (`_IsPacking`). Its DLL goes into
  `lib/`, and checkout projects still compile against Spine types (`SpineFigures.StateOf`).
- `GenerateDocumentationFile` is on. CS1591 (undocumented member), CS1573 (unlisted parameter) and CS0419 (a cref to an
  overload group) are suppressed; every other doc-comment check is an error.
- Symbols ship as a `.snupkg` with SourceLink (`PublishRepositoryUrl`, `EmbedUntrackedSources`).
- Packing is always Release, so the Debug-only `MainframeContentSource` attribute (UI hot reload from the checkout)
  never reaches a package.

### API compatibility

The engine's pack runs the .NET SDK's package validation (`EnablePackageValidation`, no extra package): it downloads
the last release named by `PackageValidationBaselineVersion` (1.2.3 for the 1.3 line) from nuget.org and compares the
public API of every assembly in `lib/`. A removed or changed public member, or a member added to an interface, fails
`just pack`, CI's `template (package)` job and the release's `package` job with a `CP` error that names the member.

- **An accidental break:** restore the member, or keep the old signature beside the new one.
- **An intended break:** add it to [`MainframeEngine/CompatibilitySuppressions.xml`](../../MainframeEngine/CompatibilitySuppressions.xml)
  with `dotnet pack MainframeEngine/MainframeEngine.csproj -c Release -p:ApiCompatGenerateSuppressionFile=true`,
  review the diff and name the break in the PR description. The file is the list of what a game on 1.2.3 may have to
  change.
- **CP0003** (assembly version below the baseline's) is off: only a release stamps the version, and every other pack is
  `0.0.0-dev`.
- **After a release:** raise `PackageValidationBaselineVersion` only at a new minor line; from 2.0.0 the baseline is
  2.0.0.

Breaks between 1.2.3 and 1.3 in the file: the `Zzfx*` types (ADR 0304: the engine ships no sound synthesis),
`CloudField.ValueNoise`, `FrameData.UpscalePad1`, the constructors of the record structs `FrameEnvironment`,
`MaterialRenderState`, `PipelineKey` and `SurfaceShaderSource.EntryParameters` (their member lists changed), and the new
interface members `IVulkanContext.TaaSupersampledHistory`, `IWindowControl.GrabFocus` and
`IWindowControl.RequestAttention` (they break only a game that implements those interfaces).

## Versioning and release

One version for the editor, the engine and the templates: the release tag `vX.Y.Z` ([Release & versioning](release.md)).
[`publish.yml`](../../.github/workflows/publish.yml) works as follows:

- Its `package` job packs `MainframeEngine.X.Y.Z.nupkg` + `.snupkg` and `MainframeEngine.Templates.X.Y.Z.nupkg`.
- The `release` job attaches the `.nupkg` files to the GitHub Release.
- After the tag and the release exist, the same job pushes both packages to nuget.org. nuget.org packages can only be
  unlisted, so a failed release must never leave one behind.

**Trusted Publishing, no stored API key.** The `release` job has `id-token: write`. `NuGet/login` sends GitHub's OIDC
token (repository, workflow, environment) to nuget.org, which checks it against a trusted publishing policy and returns
an API key valid for one hour. The policy on nuget.org (username → **Trusted Publishing**) is set as follows:
- **Policy owner:** `Mainframe-Games`, the organization.
- **Repository owner:** `Mainframe-Games`.
- **Repository:** `mainframe-engine`.
- **Workflow file:** `publish.yml`.
- **Environment:** `release`.
- **Scopes:** new packages and new versions, glob `MainframeEngine*`.

There are no secrets. `NUGET_USER` in `publish.yml` (`brogan`) is the nuget.org username of the member who created the
policy. A policy stays active while that member belongs to the organization; if someone else re-creates it, change
`NUGET_USER` to their username.

**Ownership.** On nuget.org a package belongs to the owner that first pushes its id, here the policy's owner. The
`Authors` metadata ("Mainframe Games") is only display text. Both ids therefore belong to the organization, and its
members manage them. Reserving the `MainframeEngine` id prefix (a request to nuget.org) is optional: it adds the
verified check mark and stops others from using `MainframeEngine.*`.

## Template and editor

- **Template.** `dotnet new install MainframeEngine.Templates` (nuget.org), from a checkout, or the copy the editor
  ships. `dotnet new mfgame` defaults to `--engine-source package`, which writes
  `<PackageReference Include="MainframeEngine" Version="$(MainframeEngineVersion)" />`. The version comes from
  `--engine-version`, which defaults to the template package's own version. From a checkout's source template the
  default is `0.0.0-dev`, so pass a release, or use `--engine-source project --engine-path …`.
  - The game's `Directory.Build.props` sets `ImportDirectoryPackagesProps=false`, so a game inside a repository that
    uses central package management still builds.
  - Details: [Projects & GameHost → Template](../engine/project-and-gamehost.md#template).
- **Editor.**
  - The published editor ships the template (`Templates/mfgame`).
  - New Project's Engine row chooses between two sources:
    - **package**: MainframeEngine at the editor's own version. It is the default in a release editor and needs no
      checkout.
    - **engine checkout**: forced in development builds (`0.0.0-dev` has no package).
  - Details: [Editor → Projects](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/editor.md#projects).

## Tests

- `build/template-smoke.sh` runs in two modes. `ENGINE_SOURCE=project` is `just template-smoke`.
  `ENGINE_SOURCE=package` (`just template-smoke-package`, CI job `template` on Linux/lavapipe) works like this:
  1. It packs this checkout as `0.0.0-smoke.<timestamp>` into a local feed (`build/pack-nuget.sh`: both packages,
     after building `mf-l10n` and `mf-export`).
  2. It installs the template from the packed `MainframeEngine.Templates` and creates the game with no options. It
     checks that the game references `MainframeEngine` of that version (the stamped default) and adds a `nuget.config`
     for the feed.
  3. It builds the game, runs 30 frames (no `[ERROR]`, a screenshot) and publishes it for the host RID.
  4. It checks the engine content, the compiled `.mo`, `mfrmlui` and the `steamworks/` shim builds in both outputs.
  5. It packages the game for linux-x64 and win-x64 (and osx-arm64 on a Mac) with the `mf-export` that
     `MainframeExportTool` names (it must be the package's `tools/mf-export/mf-export.dll`) and checks each archive:
     executable, natives, Valve's `steam_api` for that platform, its `steamworks/` folder, none of the other platforms'
     Steam files, no `steam_appid.txt`. Then, like the checkout run, it exports a preset for the host RID with
     `mf-export --preset`, unpacks it and runs it with `--headless`.
  6. It removes the version from the package cache.
- Editor tests cover `NewProjectValidation.IsPackageVersion` and the per-source validation and `dotnet new` arguments.

## Not yet

- **An "upgrade project" action.** Moving a package game to another engine version means editing
  `MainframeEngineVersion` in its `Directory.Build.props`; scene `format` migrations already handle the data.
- **The Demo/Forest example downloads** still reference a checkout (`EnginePathRewriter`). Shipping them package-based
  is a follow-up.
- **`MainframeEngine.Sdk`** (`<Project Sdk="MainframeEngine.Sdk/X.Y.Z">`), which would hold the content rules,
  localization and RID defaults so that game projects become one-liners.
- **Pre-release packages** from `main` (`-preview.N`).

## Related docs

[Release & versioning](release.md) · [Projects & GameHost](../engine/project-and-gamehost.md) · [Editor](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/editor.md) ·
[Native libraries](natives.md) · [Localization](../localization/localization.md)

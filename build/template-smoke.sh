#!/usr/bin/env bash
# Template smoke test (CI job "template", `just template-smoke`, `just template-smoke-package`): installs the mfgame
# template from this checkout into a private template hive, creates SmokeGame, builds it with warnings as errors and
# runs its desktop project (GameHost) for a few frames with a hidden window, saving the last frame to <work-dir>/screenshot.png.
# Then it exports the game for this machine's RID with mf-export and an export preset written into its project.mfproj
# (as the editor's File › Export would), unpacks the archive and runs it headless (--headless --max-frames): Assets.mfpak
# must hold the exported project.mfproj (no presets), the asset index and the content, with nothing of them loose;
# other platforms' natives and .po sources must not ship.
# Fails on any build error, a non-zero exit code, missing engine content or catalogs, a missing screenshot or an
# [ERROR]/[FATAL] line in the game's log.
#
# ENGINE_SOURCE=project (default): SmokeGame references this checkout (--engine-source project --engine-path).
# ENGINE_SOURCE=package: this checkout is packed (build/pack-nuget.sh) into a local feed as 0.0.0-smoke.<timestamp>,
# the template is installed from that MainframeEngine.Templates package and SmokeGame is created with its defaults, so
# it references the MainframeEngine package of the same version, as a game made outside the repo does; it is then also
# published for the host RID (natives and content in the publish folder) and packaged for players for linux-x64 and
# win-x64 (and osx-arm64 on a Mac, which signs it) with the package's tools/mf-export in the old package-game form
# (archive contents, Steam files included); the export step above also uses the package's mf-export.
#
# NATIVE_AOT=1 (G19 phase 4, ADR 0259): the export preset has "nativeAot": true, and the exported folder must hold no
# managed assembly, no steamworks/ folder, no runtimeconfig, PDB or XML doc ("symbols": "separate": the executable's
# native symbols are in the symbols zip); ILC may warn only about the known third-party code (build/MainframeGame.props). `just template-smoke-aot`; the Linux run is `build/linux/run.sh aot`.
#
# usage: build/template-smoke.sh [work-dir] [frames]
# env:   ENGINE_SOURCE (project|package), CONFIGURATION (Debug), BUILD_ARGS (extra dotnet build/pack arguments),
#        SKIP_RUN=1 (build only), NATIVE_AOT=1 (export with nativeAot), HEADLESS_ONLY=1 (no windowed run: only the
#        export runs, headless; for machines without a Vulkan device, CI's native-aot job)
set -euo pipefail

repo="$(cd "$(dirname "$0")/.." && pwd)"
work="${1:-$repo/artifacts/template-smoke}"
frames="${2:-30}"
config="${CONFIGURATION:-Debug}"
source="${ENGINE_SOURCE:-project}"

rm -rf "$work"
mkdir -p "$work"
hive="$work/hive"

case "$source" in
  project)
    dotnet new install "$repo/Templates/MainframeEngine.Templates/content/mfgame" --debug:custom-hive "$hive"
    dotnet new mfgame -n SmokeGame -o "$work/SmokeGame" --engine-source project --engine-path "$repo" --studio --debug:custom-hive "$hive"
    ;;
  package)
    # A version of its own per run, so a package cache never serves an older build of the same version; removed from
    # the cache again on exit.
    version="0.0.0-smoke.$(date +%s)"
    packages="${NUGET_PACKAGES:-$HOME/.nuget/packages}"
    trap 'rm -rf "$packages/mainframeengine/$version" "$packages/mainframeengine.studio/$version"' EXIT
    PACK_ARGS="${BUILD_ARGS:-}" "$repo/build/pack-nuget.sh" "$version" "$work/feed"
    dotnet new install "$work/feed/MainframeEngine.Templates.$version.nupkg" --debug:custom-hive "$hive"
    dotnet new mfgame -n SmokeGame -o "$work/SmokeGame" --studio --debug:custom-hive "$hive"
    if ! grep -q "<MainframeEngineVersion>$version</MainframeEngineVersion>" "$work/SmokeGame/Directory.Build.props"; then
      echo "template-smoke: the packed template does not default to MainframeEngine $version:" >&2
      cat "$work/SmokeGame/Directory.Build.props" >&2
      exit 1
    fi
    cat > "$work/SmokeGame/nuget.config" <<NUGET
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="local" value="$work/feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
</configuration>
NUGET
    ;;
  *) echo "template-smoke: ENGINE_SOURCE must be project or package, not '$source'" >&2; exit 1 ;;
esac

# G19 phase 3: a template project has no saved pack key until the editor opens it; save one, as a team would commit it.
dotnet run --project "$repo/Tools/MainframeEngine.Export.Cli" -c Release -- --project "$work/SmokeGame" --init-pack-key

# A catalog, so the build's .po -> .mo step (Localization.targets, from the checkout or the package) runs too.
mkdir -p "$work/SmokeGame/Assets/locale/fr/LC_MESSAGES"
cat > "$work/SmokeGame/Assets/locale/fr/LC_MESSAGES/messages.po" <<'PO'
msgid ""
msgstr ""
"Content-Type: text/plain; charset=UTF-8\n"
"Language: fr\n"
"Plural-Forms: nplurals=2; plural=(n > 1);\n"

msgid "Hello"
msgstr "Bonjour"
PO

# ECS (issues #360, #374): a world of its own with systems on the job workers, and a check that the game's own systems and
# physics moved its entities. Every run below executes both; the NativeAOT export does so compiled by ILC, whose warnings
# fail the script.
cat > "$work/SmokeGame/SmokeGame/Src/EcsSmoke.cs" <<'CS'
using System;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace SmokeGame;

public struct SmokePosition { public float X; }
public struct SmokeVelocity { public float X; }
public struct SmokeFrozen : ITag;
public struct SmokeTime { public float Delta; }
public struct SmokeMoves { public int Count; }

public static partial class SmokeSystems
{
    [System(Schedule.FixedUpdate), Without(typeof(SmokeFrozen))]
    private static void Move(ref SmokePosition position, in SmokeVelocity velocity, Res<SmokeTime> time) =>
        position.X += velocity.X * time.Value.Delta;

    [System(Schedule.FixedUpdate), After(typeof(SmokeSystems), nameof(Move))]
    private static void Leave(Entity entity, in SmokePosition position, Commands commands)
    {
        if (position.X >= 30f)
            commands.Despawn(entity);
    }

    [System, Changed(typeof(SmokePosition))]
    private static void Watch(ReadOnlySpan<SmokePosition> positions, ResMut<SmokeMoves> moves) => moves.Value.Count += positions.Length;
}

public struct SmokeFrames { public int Count; }

public static partial class GameSmokeSystems
{
    [System(Schedule.PostUpdate)]
    private static void Check(ResMut<SmokeFrames> frames, ReadOnlySpan<LocalTransform> transforms, ReadOnlySpan<Spinner> spinners)
    {
        if (++frames.Value.Count != 25)
            return;
        if (spinners.Length == 1 && transforms[0].Rotation.Y > 0.01f)
            Log.Info("[GameSmoke] the spinner turned");
        else
            Log.Error($"[GameSmoke] {spinners.Length} spinners, the first at {transforms[0].Rotation}");
    }

    [System(Schedule.PostUpdate), With(typeof(Crate)), After(typeof(GameSmokeSystems), nameof(Check))]
    private static void Fallen(Res<SmokeFrames> frames, in LocalTransform crate)
    {
        if (frames.Value.Count != 25)
            return;
        if (crate.Translation.Y < 1.99f)
            Log.Info("[GameSmoke] the crate fell");
        else
            Log.Error($"[GameSmoke] the crate is at {crate.Translation}");
    }
}

public static class EcsSmoke
{
    public static void Run(GameSetup game)
    {
        game.World.SetResource(default(SmokeFrames));
        GameSmokeSystems.AddSystems(game.Schedules);

        using var world = new World();
        var schedules = new Schedules(world);
        SmokeSystems.AddSystems(schedules);
        world.SetResource(new SmokeTime { Delta = 1f });
        world.SetResource(default(SmokeMoves));
        for (var i = 0; i < 5000; i++)
        {
            var entity = world.Spawn(new SmokePosition(), new SmokeVelocity { X = i % 2 });
            if (i % 4 == 1)
                world.Add<SmokeFrozen>(entity);
        }

        // The last frames must allocate nothing, also where NativeAOT differs from the JIT (Span.Sort did, issue #359).
        var allocated = 0L;
        for (var frame = 0; frame < 40; frame++)
        {
            if (frame == 35)
                allocated = GC.GetAllocatedBytesForCurrentThread();
            schedules.Run(Schedule.FixedUpdate);
            schedules.Run(Schedule.Update);
            foreach (var chunk in world.Query<SmokePosition, SmokeVelocity>())
                chunk.Column<SmokePosition>();
        }

        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;

        // Half the entities move, half of those are frozen, and the moving ones have left at X = 30.
        var left = world.Query<SmokePosition>().EntityCount;
        if (left == 3750 && world.Resource<SmokeMoves>().Count > 0 && allocated == 0)
            Log.Info($"[EcsSmoke] ok: {left} entities left");
        else
            Log.Error($"[EcsSmoke] {left} entities left instead of 3750, {world.Resource<SmokeMoves>().Count} seen moving, {allocated} B in the last frames");
    }
}
CS
game="$work/SmokeGame/SmokeGame/Src/Game.cs"
sed -i.bak 's/^        game\.World\.SetResource(new CrateSupply .*$/&\n        EcsSmoke.Run(game);/' "$game" && rm -f "$game.bak"
grep -q 'EcsSmoke.Run(game);' "$game" || { echo "template-smoke: Game.cs has no CrateSupply to add the checks after" >&2; exit 1; }

# The editor-only folder (ADR 0241): video mode's media must never reach the build output, a publish or an archive.
mkdir -p "$work/SmokeGame/Assets/Video/Media"
printf 'not a video' > "$work/SmokeGame/Assets/Video/Media/clip.mp4"
# Nor a song: games play what Studio renders and bakes of it (ADR 0429). The game was made with --studio.
mkdir -p "$work/SmokeGame/Assets/Music"
cp "$repo/Examples/Demo/Assets/Music/demo_loop.mfsong" "$work/SmokeGame/Assets/Music/Theme.mfsong"

# The documented shader command on a tree that was never built, as on a fresh clone (issue #244): `dotnet msbuild`
# does not restore, and a package game imports the MainframeShaders target through obj/*.nuget.g.props.
desktop="$work/SmokeGame/SmokeGame.Desktop/SmokeGame.Desktop.csproj"
find "$work/SmokeGame" -type d \( -name obj -o -name bin \) -prune -exec rm -rf {} +
dotnet msbuild "$desktop" -restore -t:MainframeShaders -p:MainframeShadersCommand=check -nologo -v:m

# shellcheck disable=SC2086 # BUILD_ARGS is a list of arguments
dotnet build "$work/SmokeGame/SmokeGame.slnx" -c "$config" -warnaserror ${BUILD_ARGS:-}

out="$work/SmokeGame/SmokeGame.Desktop/bin/$config/net11.0"
# What EcsSmoke.cs writes into the game's log when all went well.
require_systems() {
  for line in 'EcsSmoke: ok' 'GameSmoke: the spinner turned' 'GameSmoke: the crate fell'; do
    if ! grep -qF "$line" "$1"; then
      echo "template-smoke: the game did not log '$line' ($1)" >&2
      exit 1
    fi
  done
}
# The game's files, then the engine's content (copied by the engine project or the package) and the compiled catalog.
require() {
  for required in "${@:2}"; do
    if [ ! -e "$1/$required" ]; then
      echo "template-smoke: $required is missing from $1" >&2
      exit 1
    fi
  done
}
engine_files=(Assets/UI/widgets/widgets.rcss Assets/Shaders/Mesh/Mesh.vk.vert.spv Assets/locale/fr/LC_MESSAGES/messages.mo)
require "$out" SmokeGame.Desktop.dll SmokeGame.dll project.mfproj Assets/Settings/AudioBusLayout.mfres Assets/icon.png "${engine_files[@]}"
# Lists what must not be there: the editor-only folder.
forbid() {
  for forbidden in "${@:2}"; do
    if [ -e "$1/$forbidden" ]; then
      echo "template-smoke: $1 must not contain $forbidden" >&2
      exit 1
    fi
  done
}
forbid "$out" Assets/Video Assets/Music/Theme.mfsong
# The debug server (ADR 0434) is in a Debug build, and in no Release build or export.
# So is Studio, with its helper (ADR 0429).
case "$(uname -s)" in MINGW* | MSYS* | CYGWIN*) studio_host=mfplughost.exe ;; *) studio_host=mfplughost ;; esac
dev_files=(MainframeEngine.DevTools.dll MainframeEngine.Studio.dll MainframeEngine.Studio.Daw.dll)
if [ "$config" = "Debug" ]; then require "$out" "${dev_files[@]}" "$studio_host"; else forbid "$out" "${dev_files[@]}" "$studio_host"; fi
# Steamworks: both Facepunch builds behind the engine's shim (the engine loads this OS's) and every steam_api native.
steam_files=(steamworks/win64/MainframeEngine.Steamworks.dll steamworks/win64/Facepunch.Steamworks.Win64.dll
  steamworks/posix/MainframeEngine.Steamworks.dll steamworks/posix/Facepunch.Steamworks.Posix.dll)
require "$out" "${steam_files[@]}"
# The licences of the code in the engine go with every copy of the game.
notices=THIRD_PARTY_NOTICES.MainframeEngine.md
require "$out" "$notices"

# Surface shaders (ADR 0237): the template's example ships its SPIR-V, the build copies the engine's shader modules to
# .mainframe/shaders/include (for editors), and the MainframeShaders target checks the game's shaders with mf-shaders
# (the package's in a package game) and, with slangc on PATH, builds a new one.
require "$out" Assets/Shaders/example.slang Assets/Shaders/example.slang.vert.spv Assets/Shaders/example.slang.mflayout.json
require "$work/SmokeGame" .mainframe/shaders/include/mainframe/spatial.slang .mainframe/shaders/include/frame.slang .vscode/settings.json
dotnet msbuild "$desktop" -restore -t:MainframeShaders -p:MainframeShadersCommand=check -nologo -v:m
if command -v slangc > /dev/null 2>&1 || [ -x "${VULKAN_SDK:-/nonexistent}/bin/slangc" ]; then
  sed 's/float glow = 0.6;/float glow = 0.8;/' "$work/SmokeGame/Assets/Shaders/example.slang" > "$work/SmokeGame/Assets/Shaders/smoke.slang"
  dotnet msbuild "$desktop" -restore -t:MainframeShaders -nologo -v:m
  require "$work/SmokeGame" Assets/Shaders/smoke.slang.frag.spv Assets/Shaders/smoke.slang.shadow.vert.spv Assets/Shaders/smoke.slang.mflayout.json
  dotnet msbuild "$desktop" -restore -t:MainframeShaders -p:MainframeShadersCommand=check -nologo -v:m
else
  echo "template-smoke: slangc is not on PATH; the game's shaders were checked, not built."
fi

# Package games publish per RID: NuGet copies that RID's natives, the package's targets the engine content.
if [ "$source" = "package" ]; then
  case "$(uname -s)-$(uname -m)" in
    Darwin-*) rid=osx-arm64 rmlui=libmfrmlui.dylib ;;
    Linux-*) rid=linux-x64 rmlui=libmfrmlui.so ;;
    *) rid=win-x64 rmlui=mfrmlui.dll ;;
  esac
  # shellcheck disable=SC2086 # BUILD_ARGS is a list of arguments
  dotnet publish "$work/SmokeGame/SmokeGame.Desktop/SmokeGame.Desktop.csproj" -c "$config" -r "$rid" --self-contained false \
    -o "$work/publish" -warnaserror ${BUILD_ARGS:-}
  case "$rid" in
    win-*) steam_variant=win64 ;;
    *) steam_variant=posix ;;
  esac
  require "$work/publish" "$rmlui" SmokeGame.Desktop.dll project.mfproj Assets/Settings/AudioBusLayout.mfres "${engine_files[@]}" \
    "steamworks/$steam_variant/MainframeEngine.Steamworks.dll"
  forbid "$work/publish" Assets/Video Assets/Music/Theme.mfsong
  # Studio's package adds nothing to a Release publish.
  # shellcheck disable=SC2086
  dotnet publish "$work/SmokeGame/SmokeGame.Desktop/SmokeGame.Desktop.csproj" -c Release -r "$rid" --self-contained false \
    -o "$work/publish-release" -warnaserror ${BUILD_ARGS:-}
  forbid "$work/publish-release" "${dev_files[@]}" "$studio_host" Assets/Music/Theme.mfsong

  # Player builds (#48): the package's tools/mf-export, found through MainframeExportTool, makes the archives a checkout
  # makes (the old package-game.sh arguments). Cross-RID publishes work from any host; macOS bundles need a Mac (codesign).
  tool="$(dotnet msbuild "$desktop" -getProperty:MainframeExportTool)"
  case "$tool" in
    */mainframeengine/"$version"/tools/mf-export/mf-export.dll) ;;
    *) echo "template-smoke: MainframeExportTool is '$tool', not the package's tools/mf-export/mf-export.dll" >&2; exit 1 ;;
  esac
  shaders="$(dotnet msbuild "$desktop" -getProperty:MainframeShadersTool)"
  case "$shaders" in
    */mainframeengine/"$version"/tools/mf-shaders/mf-shaders.dll) ;;
    *) echo "template-smoke: MainframeShadersTool is '$shaders', not the package's tools/mf-shaders/mf-shaders.dll" >&2; exit 1 ;;
  esac
  package_rids=(linux-x64 win-x64)
  [ "$(uname -s)" = "Darwin" ] && package_rids+=(osx-arm64)
  # Lists an archive and checks entries: +path must be there, -path must not.
  check_archive() {
    local archive="$1" listing entry; shift
    case "$archive" in
      *.zip) listing="$(unzip -Z1 "$archive")" ;;
      *) listing="$(tar -tzf "$archive")" ;;
    esac
    for entry in "$@"; do
      case "$entry" in
        +*) grep -qxF "${entry:1}" <<<"$listing" || { echo "template-smoke: ${entry:1} is missing from $archive" >&2; exit 1; } ;;
        -*) ! grep -qF "${entry:1}" <<<"$listing" || { echo "template-smoke: $archive must not contain ${entry:1}" >&2; exit 1; } ;;
      esac
    done
  }
  for package_rid in "${package_rids[@]}"; do
    archive="$(dotnet "$tool" "$desktop" "$package_rid" "$work/packages" | tail -n 1)"
    base="$(basename "$archive")"; base="${base%.zip}"; base="${base%.tar.gz}"
    case "$package_rid" in
      linux-*) check_archive "$archive" "+$base/SmokeGame" "+$base/libsteam_api.so" "+$base/libmfrmlui.so" \
        "+$base/steamworks/posix/MainframeEngine.Steamworks.dll" "+$base/steamworks/posix/Facepunch.Steamworks.Posix.dll" \
        "+$base/Assets.mfpak" "+$base/$notices" "-Assets/Settings" "-Assets/Video" "-steamworks/win64" "-steam_api64.dll" "-steam_appid.txt" "-MainframeEngine.DevTools" "-MainframeEngine.Studio" "-mfplughost" "-.mfsong" ;;
      win-*) check_archive "$archive" "+$base/SmokeGame.exe" "+$base/steam_api64.dll" "+$base/mfrmlui.dll" \
        "+$base/steamworks/win64/MainframeEngine.Steamworks.dll" "+$base/steamworks/win64/Facepunch.Steamworks.Win64.dll" \
        "+$base/Assets.mfpak" "+$base/$notices" "-Assets/Settings" "-steamworks/posix" "-libsteam_api" "-steam_appid.txt" "-Assets/Video" "-MainframeEngine.DevTools" "-MainframeEngine.Studio" "-mfplughost" "-.mfsong" ;;
      osx-*)
        # Only the apphost in Contents/MacOS; the rest of the publish in Contents/MonoBundle (issue #105).
        macos="SmokeGame.app/Contents/MacOS" app="SmokeGame.app/Contents/MonoBundle"
        check_archive "$archive" "+SmokeGame.app/Contents/Info.plist" "+$macos/SmokeGame" "-$macos/SmokeGame.Desktop.dll" \
          "+$app/SmokeGame.Desktop.dll" "+$app/libsteam_api.dylib" "+$app/libmfrmlui.dylib" "+$app/libcoreclr.dylib" \
          "+$app/steamworks/posix/MainframeEngine.Steamworks.dll" "+$app/steamworks/posix/Facepunch.Steamworks.Posix.dll" \
          "+$app/Assets.mfpak" "+$app/$notices" "-Assets/Settings" "-Assets/Video" "-$macos/libmfrmlui.dylib" "-$macos/steamworks" \
          "-steamworks/win64" "-steam_api64.dll" "-steam_appid.txt" "-MainframeEngine.DevTools" "-MainframeEngine.Studio" "-mfplughost" "-.mfsong"
        # The apphost starts ../MonoBundle/SmokeGame.Desktop.dll (build/macos/BundleAppHost.targets).
        unzip -p "$archive" "$macos/SmokeGame" > "$work/packages/apphost"
        LC_ALL=C grep -aqF "../MonoBundle/SmokeGame.Desktop.dll" "$work/packages/apphost" ||
          { echo "template-smoke: $macos/SmokeGame does not start ../MonoBundle/SmokeGame.Desktop.dll" >&2; exit 1; }
        check_archive "$archive" "+SmokeGame.app/Contents/Resources/icon.icns"
        ;;
    esac
    echo "template-smoke: packaged $archive"
  done
fi

# macOS: the development app bundle named after the game, with the icon from window.icon (ADR 0182).
if [ "$(uname -s)" = "Darwin" ]; then
  app="$out/SmokeGame.app/Contents"
  plist_value() { /usr/libexec/PlistBuddy -c "Print :$1" "$app/Info.plist"; }
  if [ "$(plist_value CFBundleName)" != "SmokeGame" ] || [ "$(plist_value CFBundleExecutable)" != "SmokeGame.Desktop" ] ||
     [ "$(plist_value CFBundleIdentifier)" != "com.mainframegames.smokegame.dev" ] || [ "$(plist_value CFBundleIconFile)" != "icon.icns" ]; then
    echo "template-smoke: unexpected $app/Info.plist:" >&2
    cat "$app/Info.plist" >&2
    exit 1
  fi
  if [ ! -s "$app/Resources/icon.icns" ] || [ ! -x "$app/MacOS/SmokeGame.Desktop" ]; then
    echo "template-smoke: $out/SmokeGame.app is missing its icon or executable" >&2
    exit 1
  fi
fi

if [ "${SKIP_RUN:-0}" = "1" ]; then
  echo "template-smoke: built (run skipped)"
  exit 0
fi

# The commands the game's AGENTS.md begins with, through the mfe that the build put there. The scenarios are headless.
(cd "$work/SmokeGame" && .mainframe/mfe run --headless --no-build --configuration "$config" --frames 120)
(cd "$work/SmokeGame" && .mainframe/mfe test --no-build --configuration "$config")
# The song with the mfe of the game, and the .ogg that Studio's helper writes for it.
(cd "$work/SmokeGame" && .mainframe/mfe music describe Assets/Music/Theme.mfsong > /dev/null)
if [ "$source" = "package" ]; then
  (cd "$work/SmokeGame" && .mainframe/mfe music render Assets/Music/Theme.mfsong --out "$work/theme.ogg")
  require "$work" theme.ogg
fi

if [ "$config" = "Debug" ]; then
  # Ends with an error when the engine does not find the server.
  MAINFRAME_USER_DATA="$work/userdata-debug" dotnet "$out/SmokeGame.Desktop.dll" --headless --max-frames 5 --debug-port 0
fi

if [ "${HEADLESS_ONLY:-0}" != "1" ]; then
  # Logs go to a throwaway user-data folder, not the runner's home.
  MAINFRAME_USER_DATA="$work/userdata" dotnet "$out/SmokeGame.Desktop.dll" \
    --max-frames "$frames" --hidden --fixed-fps 60 --no-vsync --screenshot "$work/screenshot.png"

  log="$work/userdata/SmokeGame/logs/SmokeGame.log"
  if [ ! -s "$log" ]; then
    echo "template-smoke: no log file at $log" >&2
    exit 1
  fi
  if grep -E '\[(ERROR|FATAL)\]' "$log"; then
    echo "template-smoke: the game logged errors (above)" >&2
    exit 1
  fi
  require_systems "$log"
  if [ ! -s "$work/screenshot.png" ]; then
    echo "template-smoke: no screenshot at $work/screenshot.png" >&2
    exit 1
  fi
fi
# Player export (G5, docs/export/game-export.md): a preset for this machine's RID in project.mfproj (the template has
# none; its last section ends the file), exported with mf-export --preset as File › Export would, unpacked and run headless.
case "$(uname -s)-$(uname -m)" in
  Darwin-x86_64) export_rid=osx-x64 export_platform=macos ;;
  Darwin-*) export_rid=osx-arm64 export_platform=macos ;;
  Linux-*) export_rid=linux-x64 export_platform=linux ;;
  *) export_rid=win-x64 export_platform=windows ;;
esac
mfproj="$work/SmokeGame/project.mfproj"
sed -i.bak '$ d' "$mfproj" && sed -i.bak '$ s/$/,/' "$mfproj" && rm -f "$mfproj.bak"
native_aot=""
[ "${NATIVE_AOT:-0}" = "1" ] && native_aot=', "nativeAot": true, "symbols": "separate"'
cat >> "$mfproj" <<JSON
  "export": [
    { "name": "Smoke", "platform": "$export_platform", "rid": "$export_rid", "output": "export/smoke"$native_aot }
  ]
}
JSON
if [ "$source" = "package" ]; then
  mf_export=(dotnet "$tool")
else
  mf_export=(dotnet run --project "$repo/Tools/MainframeEngine.Export.Cli" -c Release --)
fi
# Entry names of a zip; PowerShell where the runner has no unzip (windows-latest from 20261207).
zip_names() {
  if command -v unzip >/dev/null; then unzip -Z1 "$1"
  else powershell -NoProfile -Command "Add-Type -AssemblyName System.IO.Compression.FileSystem; [IO.Compression.ZipFile]::OpenRead('$(cygpath -w "$1")').Entries.FullName"; fi
}
"${mf_export[@]}" --project "$work/SmokeGame" --list
"${mf_export[@]}" --project "$work/SmokeGame" --preset "Smoke" | tee "$work/export.log"
exported="$(tail -n 1 "$work/export.log")"
run_dir="$work/exported"
rm -rf "$run_dir" && mkdir -p "$run_dir"
case "$exported" in
  *.tar.gz) tar -xzf "$exported" -C "$run_dir" ;;
  # The windows-latest image from 20261207 has no unzip: PowerShell's Expand-Archive there.
  *.zip) if [ "$(uname -s)" = "Darwin" ]; then ditto -x -k "$exported" "$run_dir"
         elif command -v unzip >/dev/null; then unzip -q "$exported" -d "$run_dir"
         else powershell -NoProfile -Command "Expand-Archive -LiteralPath '$(cygpath -w "$exported")' -DestinationPath '$(cygpath -w "$run_dir")'"; fi ;;
  *) echo "template-smoke: mf-export printed '$exported', not an archive" >&2; exit 1 ;;
esac
base="SmokeGame-0.0.0-$export_rid"
case "$export_rid" in
  osx-*) app_dir="$run_dir/SmokeGame.app/Contents/MonoBundle" exe="$run_dir/SmokeGame.app/Contents/MacOS/SmokeGame" ;;
  win-*) app_dir="$run_dir/$base" exe="$run_dir/$base/SmokeGame.exe" ;;
  *) app_dir="$run_dir/$base" exe="$run_dir/$base/SmokeGame" ;;
esac
# G19: the content and the project file are in Assets.mfpak; nothing of them ships loose. Its files, written out by
# mf-export --pack-extract, are checked as the loose layout was.
require "$app_dir" Assets.mfpak
forbid "$app_dir" Assets project.mfproj "${dev_files[@]}" "$studio_host"
packed="$work/exported-pack"
rm -rf "$packed"
# The pack is encrypted with the project's key: without it the files cannot be read.
if "${mf_export[@]}" --pack-list "$app_dir/Assets.mfpak" > /dev/null 2>&1; then
  echo "template-smoke: Assets.mfpak lists without the project's key: it is not encrypted" >&2
  exit 1
fi
"${mf_export[@]}" --pack-extract "$app_dir/Assets.mfpak" "$packed" --project "$work/SmokeGame"
require "$packed" project.mfproj Assets/assets.index.json Assets/Settings/AudioBusLayout.mfres Assets/locale/fr/LC_MESSAGES/messages.mo \
  Assets/UI/widgets/widgets.rcss Assets/Shaders/Mesh/Mesh.vk.vert.spv
forbid "$packed" Assets/Video Assets/Music/Theme.mfsong
if grep -q '"export"' "$packed/project.mfproj"; then
  echo "template-smoke: the exported project.mfproj still has its export presets" >&2
  exit 1
fi
if find "$app_dir" "$packed" -name '*.po' | grep -q .; then
  echo "template-smoke: the export ships .po sources" >&2
  exit 1
fi
if [ "${NATIVE_AOT:-0}" = "1" ]; then
  # One native executable: the engine, the game and the Steamworks shim are compiled into it. mf-export itself fails a
  # NativeAOT export that still has a managed assembly (ExportRunner.ManagedAssemblies reads PE metadata: native .dll
  # files ship on Windows); here, no shim folder and no runtimeconfig.
  if [ -e "$app_dir/steamworks" ] || [ -e "$app_dir/SmokeGame.Desktop.runtimeconfig.json" ]; then
    echo "template-smoke: the NativeAOT export still ships managed files:" >&2
    find "$app_dir" -name 'steamworks' -o -name '*.runtimeconfig.json' >&2
    exit 1
  fi
  if grep -E 'warning IL[0-9]+' "$work/export.log" | grep -vE 'Silk\.NET|Microsoft\.Extensions\.DependencyModel|Facepunch\.Steamworks' | grep -q .; then
    echo "template-smoke: ILC warned about code other than the known third-party assemblies:" >&2
    grep -E 'warning IL[0-9]+' "$work/export.log" | grep -vE 'Silk\.NET|Microsoft\.Extensions\.DependencyModel|Facepunch\.Steamworks' >&2
    exit 1
  fi
  # "symbols": "separate": no PDB or XML doc ships; the executable's native symbols are in the symbols zip.
  if find "$app_dir" -name '*.pdb' -o -name '*.xml' | grep -q .; then
    echo "template-smoke: the NativeAOT export ships PDBs or XML docs:" >&2
    find "$app_dir" -name '*.pdb' -o -name '*.xml' >&2
    exit 1
  fi
  symbols_zip="$(dirname "$exported")/SmokeGame-0.0.0-$export_rid-symbols.zip"
  case "$export_rid" in
    osx-*) native_symbols="SmokeGame.Desktop.dSYM/Contents/Resources/DWARF/SmokeGame.Desktop" ;;
    win-*) native_symbols="SmokeGame.Desktop.pdb" ;;
    *) native_symbols="SmokeGame.Desktop.dbg" ;;
  esac
  symbols_list="$(zip_names "$symbols_zip")" # not piped into grep -q: its early exit fails the pipe under pipefail
  if ! grep -qF "$native_symbols" <<< "$symbols_list"; then
    echo "template-smoke: $symbols_zip has no $native_symbols" >&2
    exit 1
  fi
fi
# The run report is source-generated JSON: this is its check under NativeAOT (docs/tools/run-reports.md).
MAINFRAME_USER_DATA="$work/userdata-exported" "$exe" --headless --max-frames "$frames" --fail-on error \
  --report "$work/run-report.json" --log-json "$work/run-log.jsonl"
if ! grep -q '"reason": "maxFrames"' "$work/run-report.json" || ! grep -q '"p95":' "$work/run-report.json" ||
   ! grep -q '"level":"Info"' "$work/run-log.jsonl"; then
  echo "template-smoke: the exported game's run report or JSON log is wrong:" >&2
  cat "$work/run-report.json" >&2
  exit 1
fi
# A player's build has no debug server to open: wrong command line.
status=0
MAINFRAME_USER_DATA="$work/userdata-debug" "$exe" --headless --max-frames 5 --debug-port 0 || status=$?
if [ "$status" != "64" ]; then
  echo "template-smoke: the exported game took --debug-port (exit code $status, not 64)" >&2
  exit 1
fi
exported_log="$work/userdata-exported/SmokeGame/logs/SmokeGame.log"
if [ ! -s "$exported_log" ] || grep -E '\[(ERROR|FATAL)\]' "$exported_log"; then
  echo "template-smoke: the exported game logged errors or no log ($exported_log)" >&2
  exit 1
fi
require_systems "$exported_log"
echo "template-smoke: SmokeGame built and ran $frames frames; exported $exported$([ "${NATIVE_AOT:-0}" = "1" ] && echo " (NativeAOT)") and ran it headless"

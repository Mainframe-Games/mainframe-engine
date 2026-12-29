#!/usr/bin/env bash
# Packs the NuGet packages (docs/export/distribution-nuget.md) at one version:
#   MainframeEngine            the engine. mf-l10n, mf-export, mf-shaders, mfe and MainframeEngine.DevTools are built first: the package
#                              carries them (tools/, mainframe/devtools/), and they reference the engine, so its pack cannot build them.
#                              Its pack validates the public API against the last release (EnablePackageValidation in
#                              the csproj; intended breaks: MainframeEngine/CompatibilitySuppressions.xml).
#   MainframeEngine.SteamAudio Steam Audio for games that want it, with Valve's library (build/fetch-steam-audio.sh downloads it).
#   MainframeEngine.Studio     the music editor, for Debug builds of games that want it (ADR 0429).
#   MainframeEngine.Templates  dotnet new mfgame, whose default engine version is this version.
# Used by `just pack`, build/template-smoke.sh (ENGINE_SOURCE=package) and .github/workflows/publish.yml.
#
# usage: build/pack-nuget.sh [version] [out-dir]     (defaults: 0.0.0-dev, artifacts/nuget)
# env:   PACK_ARGS (extra dotnet build/pack arguments, e.g. -p:CompileShaders=false -warnaserror)
set -euo pipefail

repo="$(cd "$(dirname "$0")/.." && pwd)"
version="${1:-0.0.0-dev}"
out="${2:-$repo/artifacts/nuget}"

# shellcheck disable=SC2086 # PACK_ARGS is a list of arguments
dotnet build "$repo/Tools/MainframeEngine.L10n/MainframeEngine.L10n.csproj" -c Release -p:Version="$version" ${PACK_ARGS:-}
# shellcheck disable=SC2086
dotnet build "$repo/Tools/MainframeEngine.Export.Cli/MainframeEngine.Export.Cli.csproj" -c Release -p:Version="$version" ${PACK_ARGS:-}
# shellcheck disable=SC2086
dotnet build "$repo/Tools/MainframeEngine.ShaderBuild/MainframeEngine.ShaderBuild.csproj" -c Release -p:Version="$version" ${PACK_ARGS:-}
# shellcheck disable=SC2086
dotnet build "$repo/Tools/MainframeEngine.Cli/MainframeEngine.Cli.csproj" -c Release -p:Version="$version" ${PACK_ARGS:-}
dotnet build "$repo/MainframeEngine.DevTools/MainframeEngine.DevTools.csproj" -c Release -p:Version="$version" ${PACK_ARGS:-}
dotnet pack "$repo/MainframeEngine/MainframeEngine.csproj" -c Release -p:Version="$version" -o "$out" ${PACK_ARGS:-}
"$repo/build/fetch-steam-audio.sh"
# shellcheck disable=SC2086
dotnet pack "$repo/MainframeEngine.SteamAudio/MainframeEngine.SteamAudio.csproj" -c Release -p:Version="$version" -o "$out" ${PACK_ARGS:-}
# shellcheck disable=SC2086
dotnet pack "$repo/MainframeEngine.Studio.Daw/MainframeEngine.Studio.Daw.csproj" -c Release -p:Version="$version" -o "$out" ${PACK_ARGS:-}
# shellcheck disable=SC2086
dotnet pack "$repo/Templates/MainframeEngine.Templates/MainframeEngine.Templates.csproj" -c Release -p:Version="$version" -o "$out" ${PACK_ARGS:-}

# A file whose Git LFS objects the checkout lacks packs as its pointer (publish.yml's package job pulls only some paths;
# #168 shipped the template's icon.png that way). Fail on any packed pointer instead of releasing it.
lfs_header='version https://git-lfs.github.com/spec/v1'
unpacked="$(mktemp -d)"
trap 'rm -rf "$unpacked"' EXIT
pointers=()
for pkg in "MainframeEngine.$version.nupkg" "MainframeEngine.SteamAudio.$version.nupkg" "MainframeEngine.Studio.$version.nupkg" "MainframeEngine.Templates.$version.nupkg"; do
    unzip -q "$out/$pkg" -d "$unpacked/$pkg"
    while IFS= read -r -d '' file; do
        # Pointers are at most 1024 bytes (the LFS spec); tr drops NULs so binary files do not warn.
        if [[ "$(head -c ${#lfs_header} "$file" | tr -d '\0')" == "$lfs_header" ]]; then
            pointers+=("$pkg: ${file#"$unpacked/$pkg/"}")
        fi
    done < <(find "$unpacked/$pkg" -type f -size -1025c -print0)
done
if ((${#pointers[@]})); then
    echo "pack-nuget: Git LFS pointers packed instead of their files (git lfs pull those paths):" >&2
    printf '  %s\n' "${pointers[@]}" >&2
    exit 1
fi

# The licences of the code in a package ask that they go with it, and a published version cannot be replaced.
for pkg in "MainframeEngine.$version.nupkg" "MainframeEngine.Studio.$version.nupkg"; do
    for file in LICENSE THIRD_PARTY_NOTICES.md; do
        [[ -s "$unpacked/$pkg/$file" ]] || { echo "pack-nuget: $pkg has no $file" >&2; exit 1; }
    done
done
if grep -l '<description>Package Description</description>' "$unpacked"/*/*.nuspec >&2; then
    echo "pack-nuget: a package has no <Description>" >&2
    exit 1
fi

echo "pack-nuget: $out/MainframeEngine.$version.nupkg, $out/MainframeEngine.SteamAudio.$version.nupkg, $out/MainframeEngine.Studio.$version.nupkg, $out/MainframeEngine.Templates.$version.nupkg"

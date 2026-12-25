#!/usr/bin/env bash
# Downloads Valve's Steam Audio for MainframeEngine.SteamAudio (docs/audio/steam-audio.md): the library of each platform and its licences,
# into artifacts/steam-audio, which is not committed. Does nothing when that version is there already.
#
# usage: build/fetch-steam-audio.sh
set -euo pipefail

version=4.8.1
sha256=4a0aa5ec1176f38f0b0993a37c2259d9e86f27e22d5e24f83ec4c3cb9a1d5449 # of steamaudio_4.8.1.zip
license_sha256=cfc7749b96f63bd31c3c42b5c471bf756814053e847c10f3eb003417bc523d30 # of LICENSE.md at that tag; the zip has only those of others

repo="$(cd "$(dirname "$0")/.." && pwd)"
out="$repo/artifacts/steam-audio"
if [[ -f "$out/VERSION" && "$(cat "$out/VERSION")" == "$version" ]]; then
    echo "fetch-steam-audio: $version is in $out"
    exit 0
fi

check() { # file, sha256
    if command -v sha256sum >/dev/null; then
        echo "$2  $1" | sha256sum -c --quiet -
    else
        echo "$2  $1" | shasum -a 256 -c -
    fi
}

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
curl -fsSL --retry 3 -o "$work/steamaudio.zip" "https://github.com/ValveSoftware/steam-audio/releases/download/v$version/steamaudio_$version.zip"
check "$work/steamaudio.zip" "$sha256"
curl -fsSL --retry 3 -o "$work/LICENSE.md" "https://raw.githubusercontent.com/ValveSoftware/steam-audio/v$version/LICENSE.md"
check "$work/LICENSE.md" "$license_sha256"

files=(steamaudio/THIRDPARTY.md steamaudio/lib/windows-x64/phonon.dll steamaudio/lib/linux-x64/libphonon.so steamaudio/lib/osx/libphonon.dylib)
if command -v unzip >/dev/null; then
    unzip -q "$work/steamaudio.zip" "${files[@]}" -d "$work"
else # as on GitHub's Windows images; the tar of Windows reads zips, that of Git does not
    "$(cygpath "$SYSTEMROOT")/System32/tar.exe" -xf "$(cygpath -w "$work/steamaudio.zip")" -C "$(cygpath -w "$work")" "${files[@]}"
fi
rm -rf "$out"
for rid in win-x64 linux-x64 osx-arm64 osx-x64; do # the macOS file is for both
    mkdir -p "$out/runtimes/$rid/native"
    case "$rid" in
        win-x64) cp "$work/steamaudio/lib/windows-x64/phonon.dll" "$out/runtimes/$rid/native/" ;;
        linux-x64) cp "$work/steamaudio/lib/linux-x64/libphonon.so" "$out/runtimes/$rid/native/" ;;
        osx-*) cp "$work/steamaudio/lib/osx/libphonon.dylib" "$out/runtimes/$rid/native/" ;;
    esac
done
mkdir -p "$out/licenses"
cp "$work/LICENSE.md" "$out/licenses/STEAM-AUDIO-LICENSE.md"
cp "$work/steamaudio/THIRDPARTY.md" "$out/licenses/STEAM-AUDIO-THIRDPARTY.md"
echo "$version" > "$out/VERSION"
echo "fetch-steam-audio: $version is in $out"

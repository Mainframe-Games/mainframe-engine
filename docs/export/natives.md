# Native libraries

## Purpose

How the engine's own native libraries are laid out, built, tested, shipped and refreshed.

| Library | Built from | P/Invoke name | Files |
|---|---|---|---|
| ENet | `Native/ENet/upstream`: nxrighthere/ENet-CSharp submodule, tag `2.4.8` | `enet` (ENet-CSharp 2.4.8) | `enet.dll`, `libenet.so`, `libenet.dylib` |
| RmlUi shim | `Native/RmlUi`: in-house C ABI over RmlUi 6.3 + FreeType 2.14.3 | `mfrmlui` | `mfrmlui.dll`, `libmfrmlui.so`, `libmfrmlui.dylib` |
| SVG rasteriser | `Native/Svg`: in-house C ABI over ThorVG 1.0.3 (Godot 4.7.2's vendored copy, PNG loader off; ADR 0112) | `mfsvg` | `mfsvg.dll`, `libmfsvg.so`, `libmfsvg.dylib` |
| Mesh simplifier | `Native/MeshOpt`: in-house C ABI over meshoptimizer 1.3 (submodule; ADR 0256), for generated LODs | `mfmeshopt` | `mfmeshopt.dll`, `libmfmeshopt.so`, `libmfmeshopt.dylib` |
| Block compression | `Native/Bcn`: in-house C ABI over bc7enc_rdo's portable `bc7enc`, `rgbcx` and `bc7decomp` (submodule; ADR 0301), BC1/BC3/BC4/BC5/BC7 encode and decode | `mfbcn` | `mfbcn.dll`, `libmfbcn.so`, `libmfbcn.dylib` |
| 3D physics | `Native/Jolt`: in-house C ABI over Jolt Physics 5.7.0 (submodule; ADR 0341), for bodies, steps and queries in bulk | `mfjolt` | `mfjolt.dll`, `libmfjolt.so`, `libmfjolt.dylib` |

Valve's `steam_api` (`steam_api64.dll`, `libsteam_api.so`, `libsteam_api.dylib`) also lives in
`MainframeEngine/runtimes/<rid>/native`, but it is not ours: see [Valve's steam_api](#valves-steam_api).

[Studio](../audio/studio.md#the-helper-program)'s helper **`mfplughost`** is a program, not a library: `Native/PluginHost`, over libogg 1.3.6, libvorbis
1.3.7, RtMidi 6.0.0 and the hosting part of the VST 3 SDK 3.8.1 (submodules), in `MainframeEngine.Studio/runtimes/<rid>/native`. It is a CMake build of its own, so that a change to it leaves
the libraries' lock entries alone.

Decisions: [ADR 0001](../../memory/decisions/0001-enet-natives-built-in-ci.md) (ENet) and
[ADR 0002](../../memory/decisions/0002-rmlui-native-shim.md) (RmlUi shim, ABI rules, licence finding).

## Layout

```
Native/
  CMakeLists.txt            top level: options MF_NATIVES_ENET, MF_NATIVES_RMLUI, MF_NATIVES_SVG, MF_NATIVES_MESHOPT, MF_NATIVES_BCN,
                            MF_NATIVES_JOLT (all ON)
  build.sh                  local build + test (+ --stage into runtimes/) for macOS / Linux
  natives-lock.sh           update / verify Native/natives.lock
  natives.lock              provenance of the committed binaries (generated)
  ENet/
    CMakeLists.txt          shared library `enet`, exports limited to enet_*
    exports.macos.txt       ld64 export list
    exports.linux.map       GNU ld version script
    pinvoke-exports.txt     the 65 entry points ENet-CSharp 2.4.8 P/Invokes
    tests/                  enet_exports, enet_smoke
    upstream/               submodule (nxrighthere/ENet-CSharp @ 2.4.8)
  RmlUi/
    CMakeLists.txt          shared library `mfrmlui` (RmlUi Core + Debugger + FreeType, all static)
    include/mfrmlui.h       public C header: the ABI contract
    shim/                   C++ implementation, export lists, NOTICE.md
    tests/                  mfrmlui_exports, mfrmlui_smoke
    external/RmlUi/         submodule (mikke89/RmlUi @ 6.3)
    external/freetype/      submodule (freetype/freetype @ VER-2-14-3)
  MeshOpt/
    CMakeLists.txt          shared library `mfmeshopt` (meshoptimizer's simplifier, vertex cache and allocator, static)
    include/mfmeshopt.h     public C header: abi/library version, simplify, simplify_scale, optimize_vertex_cache
    shim/                   C++ implementation (argument checks before meshoptimizer's asserts), export lists
    tests/                  mfmeshopt_smoke
    external/meshoptimizer/ submodule (zeux/meshoptimizer @ v1.3)
  Bcn/
    CMakeLists.txt          shared library `mfbcn` (bc7enc, rgbcx, bc7decomp static; bc7e.ispc, Apache-2.0, not built)
    include/mfbcn.h         public C header: abi version, block bytes, encode and decode by block rows, flags
    shim/                   C++ implementation (edge-repeat padding, argument and size checks), export lists
    tests/                  mfbcn_smoke
    external/bc7enc_rdo/    submodule (richgel999/bc7enc_rdo @ b9438627)
  Jolt/
    CMakeLists.txt          shared library `mfjolt` (Jolt, static; the deterministic build; SSE4.2 on x64); MF_JOLT_ASSERTS=ON for Jolt's asserts
    include/mfjolt.h        public C header: shapes, worlds, bodies and changes to them, poses and rays in arrays, shape queries, joints, the step and its workers, state hash
    shim/                   C++ implementation, `job_system` (Jolt's jobs on the caller's threads), `island_batch` (the solver's islands in batches, put into a copy of Jolt's `PhysicsSystem.cpp` by CMakeLists.txt), `world` (layers, contacts), `queries`, `joints`, export lists
    tests/                  mfjolt_smoke
    external/JoltPhysics/   submodule (jrouwe/JoltPhysics @ v5.7.0)
  PluginHost/               the program `mfplughost`; a build of its own, not part of Native/CMakeLists.txt
    src/                    `encode` (WAV to Ogg Vorbis), `midi` (RtMidi), `plugins` and `shm` (VST3), `mainthread` (plugin windows), `protocol`, `transport` and `server` (the socket)
    vst3.cmake              the SDK's sources that are built
    tests/                  mfplughost_tests, and the plugins it loads (`plugins/`)
    external/               submodules ogg, vorbis, rtmidi, vst3sdk (with submodules of its own: `git submodule update --init --recursive`)
MainframeEngine.Studio/runtimes/<rid>/native/   mfplughost, mfplughost.exe
MainframeEngine/runtimes/
  osx-arm64/native/         libenet.dylib, libmfrmlui.dylib, libmfsvg.dylib, libmfmeshopt.dylib, libmfbcn.dylib, libmfjolt.dylib   (universal arm64 + x86_64)
  osx-x64/native/           the same universal files (NuGet does not pick osx-x64 assets for arm64, so both RIDs)
  win-x64/native/           enet.dll, mfrmlui.dll             (from natives.yml)
  linux-x64/native/         libenet.so, libmfrmlui.so         (from natives.yml)
  */native/steam_api*       Valve's steam_api64.dll / libsteam_api.so / libsteam_api.dylib (vendored, not built here)
```

## Build settings

| | macOS | Windows | Linux |
|---|---|---|---|
| Toolchain | Apple clang, Ninja | MSVC, newest Visual Studio generator, `-A x64` | GCC on ubuntu-22.04, Ninja |
| Architecture | universal `arm64;x86_64` | x64 | x86_64 |
| Minimum OS / runtime | macOS 11.0 | static CRT (`/MT`) | glibc ≤ 2.35; libstdc++/libgcc linked statically into `mfrmlui` |
| Exports | `-exported_symbols_list` (`_enet_*`, `_mfrmlui_*`) | `__declspec(dllexport)` | `--version-script` (+ `--exclude-libs,ALL`) |
| Install name / SONAME | `@rpath/lib<name>.dylib` | n/a | `lib<name>.so` (no version suffix) |

- **Visibility.** Everything linked into `mfrmlui` is compiled with `-fvisibility=hidden`. ENet relies on its export
  list only: upstream has no visibility macro, so hiding everything would hide its API too.
- **Warnings.**
  - Our code is built with `-Wall -Wextra -Wpedantic -Wshadow -Wconversion -Wsign-conversion` on clang/gcc and
    `/W4 /permissive-` on MSVC, as errors. `-DMF_NATIVES_WERROR=OFF` turns off warnings-as-errors.
  - Third-party code builds with its own settings.
  - For upstream ENet, three reviewed, benign warning categories are silenced (see `Native/ENet/CMakeLists.txt`).
  - A clean macOS build currently prints zero warnings.
- **No system dependencies.** FreeType is configured without zlib/bzip2/png/harfbuzz/brotli; it uses its bundled
  zlib. Homebrew libraries are single-architecture and would break the universal build.
- **Determinism.** On the same toolchain, rebuilding produces byte-identical binaries.

## Building locally

Requirements: CMake ≥ 3.25, Ninja (optional; `brew install cmake ninja`), a C/C++20 compiler, and the submodules:

```bash
git submodule update --init --recursive Native
```

macOS / Linux, using the helper (universal on macOS):

```bash
Native/build.sh                    # configure + build + ctest into Native/build (git-ignored)
Native/build.sh --stage            # ...and copy the libraries into MainframeEngine/runtimes/<rid>/native + update the lock
Native/build.sh -DMF_NATIVES_RMLUI=OFF   # extra CMake arguments are passed through
```

Or with plain CMake:

```bash
cmake -S Native -B Native/build -G Ninja -DCMAKE_BUILD_TYPE=Release \
      "-DCMAKE_OSX_ARCHITECTURES=arm64;x86_64" -DCMAKE_OSX_DEPLOYMENT_TARGET=11.0   # macOS only
cmake --build Native/build
ctest --test-dir Native/build --output-on-failure
```

You can also build one library on its own, e.g. `cmake -S Native/RmlUi -B Native/build/rmlui -G Ninja
-DCMAKE_BUILD_TYPE=Release`.

Windows (Developer PowerShell not required):

```powershell
cmake -S Native -B Native/build -A x64
cmake --build Native/build --config Release --parallel
ctest --test-dir Native/build -C Release --output-on-failure
```

Cross-compiling is not supported. Windows and Linux binaries come from CI.

## Tests (CTest)

| Test | What it proves |
|---|---|
| `enet_exports` | Loads the built library by path, the way .NET does, and resolves all 65 ENet-CSharp P/Invoke names |
| `enet_smoke` | Linked version is 2.4.8; a reliable packet round trip over loopback (connect, send, receive, disconnect) |
| `mfrmlui_exports` | Resolves every function declared in `mfrmlui.h`; the list is parsed from the header at configure time, currently 121 |
| `mfrmlui_smoke` | A C11 client of the header (details below) |
| `mfbcn_smoke` | ABI version and block sizes; BC1/BC3/BC4/BC5/BC7 round trips above a PSNR floor at 64², 30×18 (edge blocks) and 1×1; null pointers, unknown formats, block ranges outside the image and short buffers return errors |
| `mfjolt_smoke` | A pile of 400 bodies on a mesh ends in the same state on the caller alone and with three workers, and that state is one constant for every platform and compiler; layers and masks; rays; casts, overlaps and collisions of shapes; every change to a body; contacts; joints of every kind (also with one end state everywhere); wrong arguments and a full world return errors; all memory is given back |
| `mfmeshopt_smoke` | ABI and library version; a flat grid collapses to two triangles, locked borders keep every border vertex, a bumpy grid with normals halves with a positive error; the vertex cache order keeps every index; out-of-range indices, bad counts and strides return 0 |
| `mfplughost_tests` | WAV to Ogg and back, the command line, a protocol round trip over a socket, a lost client; a note from a virtual MIDI port and its unplugging, where the system has virtual ports; VST3 plugins scanned, played in chains, their states, edits from a plugin's window, and a crash |

What `mfrmlui_smoke` exercises:

- **Setup.** A no-op counting render interface and an in-memory file interface. It loads a font and a data-bound
  document (scalar getter, dynamic array of structs, event callback), then updates and renders it.
- **Checks.**
  - Geometry and the FreeType atlas callbacks.
  - `TranslateString`.
  - Element and attribute APIs.
  - Input routing: consumed vs propagate, click, text input.
  - Listener lifetime.
  - Data-model dirtying.
  - The debugger.
  - Hot reload.
  - Handle validation.
  - On shutdown: every compiled geometry and texture is released, and no unexpected RmlUi errors or warnings were
    logged.

## CI: `.github/workflows/natives.yml`

- **Triggers:** `workflow_dispatch`, and pull requests touching `Native/**`, both `runtimes` folders,
  `.gitmodules` or the workflow itself.
- **Jobs:**
  - **`build`** is a matrix:
    - `macos-15`: universal build, uploaded for both osx RIDs.
    - `windows-latest`: win-x64.
    - `ubuntu-22.04`: linux-x64.
    Each leg checks out with recursive submodules, builds, runs CTest, uploads `natives-<name>` (laid out as
    `MainframeEngine/runtimes/<rid>/native/*`)
    and writes the exports, dependencies and glibc level to the step summary.
  - **`collect`** merges all RIDs into **`natives-all`**: both `runtimes` folders plus a `Native/natives.lock`
    stamped for exactly these binaries.
  - **`verify-lock`** runs `Native/natives-lock.sh verify` against the committed tree.
- **Symbols** (G15.8, [Crash reporting](../tools/crash-reporting.md#symbols)): every leg builds Release with debug info (`-O3 -g`;
  MSVC `/Zi` + `/DEBUG`), then [`build/split-native-symbols.sh`](../../build/split-native-symbols.sh) strips the staged
  binaries (macOS `dsymutil` + `strip -x`, Linux `objcopy --only-keep-debug` + `--strip-debug --add-gnu-debuglink`,
  Windows the linker's `.pdb`) and uploads the symbols as **`native-symbols-<name>`**; the committed binaries stay
  stripped and `natives.lock` records binaries only. Binaries committed before this change have no debug info until
  the workflow next runs.
- **Actions:** only official ones (`actions/checkout`, `actions/upload-artifact`, `actions/download-artifact`).

## `Native/natives.lock`

Native builds are not bit-reproducible across toolchains, so CI cannot rebuild a binary and compare hashes. The lock
records provenance instead:

```
component <enet|mfrmlui> inputs <sha256 over the component's build inputs + submodule commits>
submodule <component> <path> <commit>
binary <sha256> <component> <inputs hash it was built from> <path>
```

- **Build inputs.**
  - ENet: `Native/CMakeLists.txt`, `Native/ENet/CMakeLists.txt` and the export lists.
  - mfrmlui: `Native/CMakeLists.txt`, `Native/RmlUi/CMakeLists.txt`, `include/` and `shim/`.
  - mfmeshopt: `Native/CMakeLists.txt`, `Native/MeshOpt/CMakeLists.txt`, `include/`, `shim/` and the meshoptimizer
    submodule commit.
  - mfbcn: `Native/CMakeLists.txt`, `Native/Bcn/CMakeLists.txt`, `include/`, `shim/` and the bc7enc_rdo submodule
    commit.
  - mfjolt: `Native/CMakeLists.txt`, `Native/Jolt/CMakeLists.txt`, `include/`, `shim/` and the JoltPhysics submodule
    commit.
  - mfplughost: `Native/PluginHost/CMakeLists.txt`, `vst3.cmake`, `src/` and the commits of its four submodules.
  - Tests and docs are not inputs.
- **What `verify` fails on:**
  - A runtime binary of a known component that is not in the lock (files it has no component for, such as Valve's
    `steam_api`, are ignored).
  - A missing locked binary, or one whose sha256 has changed.
  - A binary built from inputs that no longer match the tree, i.e. the sources changed but the binaries were not
    refreshed.

## Refreshing the committed binaries

After changing anything under `Native/` (or bumping a submodule):

1. Push the branch. A PR runs `natives.yml` automatically; otherwise run it from the Actions tab with
   `workflow_dispatch`.
2. When it is green, download **`natives-all`** from the run:
   `gh run download <run-id> -n natives-all -D natives-all`.
3. Copy it over the repository root:
   `cp -R natives-all/MainframeEngine natives-all/MainframeEngine.Studio natives-all/Native .`, and
   `chmod 755 MainframeEngine.Studio/runtimes/*/native/mfplughost`.
4. Run `Native/natives-lock.sh verify`, then commit the `runtimes` folders and `Native/natives.lock`.

The CI binaries are the canonical set, including the macOS ones. To iterate on macOS locally, use
`Native/build.sh --stage`. It restamps only the binaries it rebuilt, so `verify-lock` keeps flagging the other RIDs
until CI artifacts are committed.

## Valve's steam_api

`steam_api64.dll` (win-x64), `libsteam_api.so` (linux-x64) and `libsteam_api.dylib` (osx-arm64 and osx-x64: one
universal x86_64 + arm64 file) are the Steamworks SDK's `redistributable_bin`, the build Facepunch.Steamworks 2.4.1 was
made against. They are vendored binaries: `natives.yml` does not build them, they are not in `natives.lock`, and
`natives-lock.sh` ignores them (it has no component for them). Refresh them only together with
`Plugins/Facepunch.Steamworks` (same SDK version). See [Steamworks → Natives](../networking/steamworks.md#natives).

## Consuming the binaries from .NET

> This is the managed lane's job (csproj changes); the native layer only provides the files.

- **`mfrmlui`.** The managed binding (`MainframeEngine/Src/UI/Rml/`, M8) uses `[LibraryImport("mfrmlui")]` and checks
  `mfrmlui_abi_version()` when the UI server starts (`RmlCore.EnsureLibrary`: a missing or incompatible library fails
  with a clear `RmlException`). The `runtimes/` files are copied flat next to the app at build time. See
  [Game UI](../ui/game-ui.md).
- **`mfmeshopt`.** `MeshSimplifier` (`MainframeEngine/Src/Rendering/Meshes/MeshSimplifier.cs`, ADR 0256) uses
  `[LibraryImport("mfmeshopt")]`, loads it once with `NativeLibrary.TryLoad` and checks `mfmeshopt_abi_version()`; a
  missing or incompatible library makes `MeshSimplifier.IsAvailable` false (the importer warns and skips generated
  LODs) instead of throwing during import.
- **`mfbcn`.** `TextureCompression` (`MainframeEngine/Src/Imaging/TextureCompression.cs`, ADR 0301) follows the same
  pattern and checks `mfbcn_abi_version()`; without it `TextureCompression.IsAvailable` is false and textures stay
  RGBA8 with a warning. Exports keep it (`NativesPruner` drops only other platforms'): its decoder serves devices
  without BC and textures loaded in a slot the export did not cook.
- **`enet`.** The `ENet-CSharp` package ships its own natives:
  - an x86_64-only `runtimes/osx/native/libenet.dylib`, and
  - `build/ENet-CSharp.targets`, which copies `enet.dll`, `enet.dylib` and `libenet.so` next to the app.

  Exclude those package assets (e.g. `ExcludeAssets="build;native"` on the `PackageReference`) and ship ours from
  `MainframeEngine/runtimes/`, or the package's x86_64 dylib may win on Apple Silicon. Verify with
  `NativeLibrary.TryLoad` / a run of any game (e.g. the Demo) on osx-arm64.

## Licences

See [THIRD_PARTY_NOTICES.md](../../THIRD_PARTY_NOTICES.md):

- ENet and ENet-CSharp: MIT.
- RmlUi: MIT. Its bundled robin_hood/itlib are MIT, and the Courier Prime font in the Debugger is OFL.
- FreeType: FTL. Credit required: "Portions of this software are copyright © 2026 The FreeType Project
  (https://freetype.org). All rights reserved." It must appear on the credits screen (M8 task list).
- FreeType's bundled zlib: zlib licence.
- meshoptimizer (in `mfmeshopt`): MIT, notice text reproduced.
- bc7enc_rdo (in `mfbcn`: `bc7enc`, `rgbcx`, `bc7decomp`): MIT (or public domain, Unlicense), notice text reproduced.
  Its `bc7e.ispc` (Apache-2.0) is not built.
- Jolt Physics (in `mfjolt`): MIT, notice text reproduced.
- Valve's `steam_api`: © Valve Corporation, redistributed under the Steamworks SDK Access Agreement (not MIT).

The RmlUi.Net attribution is in [`Native/RmlUi/shim/NOTICE.md`](../../Native/RmlUi/shim/NOTICE.md).

## Status

| RID | enet | mfrmlui | mfsvg | mfmeshopt | mfbcn | mfjolt |
|---|---|---|---|---|---|---|
| osx-arm64 / osx-x64 | ✅ committed (CI) | ✅ committed (CI) | ✅ committed (CI) | ✅ committed (CI) | ✅ committed (CI) | ✅ committed (CI) |
| win-x64 | ✅ committed (CI) | ✅ committed (CI) | ✅ committed (CI) | ✅ committed (CI) | ✅ committed (CI) | ✅ committed (CI) |
| linux-x64 | ✅ committed (CI) | ✅ committed (CI) | ✅ committed (CI) | ✅ committed (CI; glibc 2.34) | ✅ committed (CI) | ✅ committed (CI) |

`mfjolt` came with ADR 0341, `mfbcn` with ADR 0301. Adding one changed `Native/CMakeLists.txt`, an input of every component, so such a PR commits
a fresh `natives-all` for every component and RID.

`natives-all` also carries Valve's `steam_api` files from the `collect` job's checkout, which does not fetch Git LFS:
its `steam_api64.dll` is an LFS pointer. Restore that file (`git checkout -- MainframeEngine/runtimes/win-x64/native/steam_api64.dll`)
after copying the artifact in; the lock ignores it.

## Related

[Build & platforms](build-and-platforms.md) · [Networking](../networking/networking.md) ·
[Game UI (RmlUi)](../ui/game-ui.md) · [Networking](../networking/networking.md)

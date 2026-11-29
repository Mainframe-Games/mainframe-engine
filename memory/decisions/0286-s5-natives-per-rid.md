# ADR 0286 — S5: the engine's natives build for Android and iOS from the existing CMake

- **Date:** 2026-11-29
- **Status:** accepted
- **Docs:** docs/design/future/mobile.md#platform-layer-and-project-structure, docs/design/future/mobile.md#m120--spikes,
  docs/design/natives.md, memory/plans/2026-11-29-m12-0-spikes.md

## Context

M12.0's spike S5 asks whether the engine's own natives build for the mobile RIDs (16 KB pages on Android, static
libraries on iOS) and whether the engine's P/Invoke names reach them ([ADR 0100](0100-mobile-strategy.md)). Spike branch
`spike/m12-s5-natives` (not merged), on .NET 11 ([ADR 0284](0284-dotnet-11.md)) with NDK 28.2.13676358, Xcode 27.2 and
the android 37.2.31 / ios 27.2.11039 workloads. Probe apps (not in the repo) call `mfrmlui_abi_version` and
`enet_linked_version` through `[LibraryImport("mfrmlui")]` and `[LibraryImport("enet")]`, the engine's names.

## Findings

- **Android: go, with no CMake change.** `Native/` builds with the NDK toolchain (`-DANDROID_ABI=arm64-v8a|x86_64
  -DANDROID_PLATFORM=android-29 -DANDROID_STL=c++_static`). `libenet.so` (200 KB), `libmfrmlui.so` (3.0 MB) and
  `libmfsvg.so` (5.2 MB) have every `LOAD` segment aligned to `0x4000`, need only `libc`, `libm` and `libdl`, and
  export only their ABI. NDK r28 aligns to 16 KB by default.
- **Android P/Invoke: go.** On the arm64 emulator (android-35) a Release APK with the libraries as
  `AndroidNativeLibrary` items loads them by name: `mfrmlui_abi=1.0 enet=2.4.8`. The APK passes
  `zipalign -c -P 16`, with no XA0141. The emulator image has 4 KB pages, so 16 KB pages were not run.
  - A Debug APK cannot be installed with a plain `adb install`: fast deployment keeps the assemblies out of the APK
    (`System.Private.CoreLib.dll` not found). Debug deploys go through `dotnet build -t:Install`, or
    `EmbedAssembliesIntoApk`.
- **iOS: go, with one CMake switch.** The shims build as static libraries (`MF_NATIVES_STATIC`; the export lists
  apply only to shared builds). `libtool -static` merges each shim with its dependencies (RmlUi, its debugger and
  FreeType; ThorVG) into one `.a`, and `xcodebuild -create-xcframework` packs the device and simulator slices
  (arm64, iOS 16.0).
- **iOS P/Invoke: go on both runtimes, in the simulator.**
  - The default .NET 11 iOS runtime is **CoreCLR** (the app ships `libcoreclr.dylib`), not Mono. A
    `NativeLibrary.SetDllImportResolver` that maps `"mfrmlui"`/`"enet"` to `NativeLibrary.GetMainProgramHandle()`
    works **only when the symbols are exported from the app binary**: .NET for iOS exports P/Invoke targets only for
    `"__Internal"`, so named libraries need a `<ReferenceNativeSymbol Include="…" SymbolType="Function" />` per
    function (`EntryPointNotFoundException` without it).
  - NativeAOT with `<DirectPInvoke Include="mfrmlui;enet" />` binds the symbols at link time; the app has no `.dll`
    (5.3 MB) and the probe passes (`aot=True`). On the simulator NativeAOT is built with `dotnet build
    -p:PublishAot=true -p:_IsPublishing=true`; `dotnet publish` needs a device RID.
  - Not run on the iPhone (signing) — S1 does.
- **Third-party natives on iOS come from packages:** `Ultz.Native.SDL` 2.32.10 ships static `libSDL2.a` for ios
  (arm64, arm64e) and iossimulator (arm64, x86_64), iOS 14+; `Silk.NET.MoltenVK.Native` 2.23 ships static
  `libMoltenVK.a`, iOS 13+. Neither needs a build of ours.
- **`mfsvg` is a run-time native** (`Imaging/Svg.cs`: UI SVG images and `.svg` textures). The proposal's natives
  table missed it; it builds for both platforms like the others. `mfmeshopt` is import-time only (generated LODs) and
  stays desktop-only.
- **Tooling pins the host:** the iOS workload requires the matching Xcode (27.2.11039 needs Xcode 27.2; with 27.1 the
  build stops at MT180/MT4162), and the Android workload compiles against API 37 only (`platforms;android-37.0`).
  The Xcode 27.1 simulator runtime only supports the iPhone Duo device type.

## Decision

- **Go:** the mobile natives come from `Native/`'s CMake in two new `natives.yml` legs (android-arm64 and android-x64
  shared, ios xcframeworks static), as the proposal says. M12.1 adds `MF_NATIVES_STATIC` and the `libtool` merge, and
  `mfsvg` joins `enet` and `mfrmlui` on both platforms.
- **The engine keeps its P/Invoke names.** `MainframeEngine.iOS` registers the main-program resolver for `mfrmlui`,
  `enet`, `mfsvg` (and Silk's names, S1) and generates a `ReferenceNativeSymbol` item for every exported function from
  the shims' export lists; NativeAOT heads add `DirectPInvoke` for the same libraries. The proposal's "Mono
  main-program resolver" is the CoreCLR resolver now.
- **SDL2 for Android stays open:** Silk 2.23's `libSDL2.so`/`libmain.so` are 4 KB aligned (checked at S1's pre-check),
  so it must be built from source with `SDLActivity`. The owner deferred fetching SDL's source (2026-11-29); S1
  depends on it.

## Ruled out

- **`"__Internal"` library names on iOS.** The engine is one `net11.0` assembly for every platform; a per-platform
  library name would need a second build of it.
- **Dynamic frameworks for the shims on iOS.** Allowed by the App Store, but each costs launch time and a signed
  bundle, and NativeAOT links static libraries directly.

## Revisit when

- SDL2's Android build lands (S1), or a 16 KB-page device or emulator image is available.
- .NET for iOS exports named-library P/Invokes itself (the `ReferenceNativeSymbol` list goes away).

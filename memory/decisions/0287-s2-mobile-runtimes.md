# ADR 0287 — S2: NativeAOT for iOS releases, CoreCLR for Android releases

- **Date:** 2026-11-30
- **Status:** accepted
- **Docs:** docs/design/future/mobile.md#aot-app-size-and-startup, docs/design/future/mobile.md#m120--spikes,
  memory/plans/2026-11-29-m12-0-spikes.md

## Context

M12.0's spike S2 picks the .NET runtime per mobile platform on the then-current SDK ([ADR 0100](0100-mobile-strategy.md),
[ADR 0284](0284-dotnet-11.md)): publish the template game per candidate, triage the trim/AOT warnings, compare size,
startup and frame time. Spike branch `spike/m12-s2-runtime` (not merged; `spikes/m12-s2/`), on .NET SDK 11.0.100 with
the ios 27.2.11039 and android 37.2.31 workloads.

The bench is a template game (`dotnet new mfgame --engine-source project`) with spike-only iOS and Android heads. Each
head runs the project through `HeadlessHost` (the template scene plus 400 rigid boxes that fall into a pile, so physics,
the tree and transforms stay busy), times 600 updates, and logs process start → `Main`/`OnCreate`, `Main` → first
update, and the update time. No window: S1 has no SDL host yet, so the GPU side is not in the numbers. A guarded call to
`GameHost.Run` keeps the windowed engine reachable, so the trimmer and ILC see what a real head compiles.

## Candidates

- **Mono is gone:** `UseMonoRuntime=true` fails with NETSDK1242 on both platforms in .NET 11. Each platform chooses
  between CoreCLR (the default) and NativeAOT.
- **Android NativeAOT is still a preview:** `PublishAot=true` builds and runs, and the SDK logs XA1040 as a message (not a
  warning): "a preview feature and not yet suitable for production use".
- **iOS NativeAOT is supported** (since .NET 9). On the simulator it builds with `dotnet build -p:PublishAot=true
  -p:_IsPublishing=true` ([ADR 0286](0286-s5-natives-per-rid.md)).

## Measurements

Ranges over 3–5 cold launches; the update is the headless step (CPU only). The emulator and simulator are on an Apple
Silicon Mac. No phone ran it: the iPhone 14 Pro was not connected, and the owner has no Android phone.

| Platform | Runtime | Package | Process → `Main` | `Main` → first update | Update mean (p50) |
|---|---|---|---|---|---|
| macOS arm64 (reference) | CoreCLR JIT | — | 161–217 ms | 65–95 ms | 1.0–1.4 ms |
| macOS arm64 (reference) | NativeAOT | 24 MB executable | 7 ms | 4–10 ms | 0.34–0.49 ms |
| iOS simulator | CoreCLR | — | 1.87–1.95 s ¹ | 27–48 ms | 0.44–0.63 ms |
| iOS simulator | NativeAOT | — | 1.62–1.68 s ¹ | 8 ms | 0.43–0.50 ms |
| iOS device (unsigned build) | CoreCLR | 83 MB `.app` ² | not run | not run | not run |
| iOS device (unsigned build) | NativeAOT | 59 MB `.app` ² | not run | not run | not run |
| Android emulator (arm64, API 35) | CoreCLR (R2R, trimmed) | 35 MB APK (33 MB full trim) | 146–341 ms ³ | 55–148 ms | 0.63–1.5 ms (p50) |
| Android emulator (arm64, API 35) | NativeAOT | 27 MB APK | 34–119 ms ³ | 9–69 ms | 0.58–0.86 ms (p50) |

1. `simctl launch` overhead dominates (the process starts long before the app's code runs). The difference between
   the two runtimes, about 250 ms, is the useful part.
2. Both include 31 MB of content (14 MB of it is the engine's `Assets/` twice, a layout artifact of the spike). CoreCLR:
   a 4.8 MB executable, a 32 MB composite ReadyToRun framework and a 4.1 MB `libcoreclr`. NativeAOT: a 27 MB executable.
3. To `OnCreate`. `am start -W` TotalTime (to the first drawn activity) was 423–573 ms for CoreCLR and 329–527 ms for
   NativeAOT. The emulator is noisy: update p95 is 2–6 ms for both runtimes.

- **The simulator does not show the device's CoreCLR.** On the simulator CoreCLR JITs (`IsDynamicCodeSupported` is true).
  On a device it runs ReadyToRun code plus an interpreter, so its update time on the iPhone is still unknown.

## Warnings

The same on every candidate, and all explained:

- **Silk.NET:**
  - IL2104 (trim) for `Silk.NET.Windowing.Common` and `Silk.NET.Input.Common`; Android adds `Silk.NET.Maths` and
    `Silk.NET.Windowing.Sdl`.
  - IL3000 and IL3002 for its deps.json native-library path resolver.
  - These are the desktop NativeAOT set ([ADR 0259](0259-native-aot-exports.md)): the platform discovery and path
    resolver that the engine does not use. Facepunch.Steamworks does not appear, because mobile has no Steam.
- **None from the other dependencies.** Jitter2, Box2D.NET, GetText.NET, SoundFlow, NVorbis, StbImageSharp and
  spine-csharp produce no trim or AOT warnings.
- **IL2045 from the engine, on trimmed CoreCLR builds only.**
  - iOS device builds default to `MobileAggressiveAttributeTrimming=true`, which removes every
    `AssemblyMetadataAttribute` and `DebuggableAttribute`. The engine reads them in four places: `GameHost.BuiltAsDemo`,
    `GameHost.IsDevelopmentRun`, `GameHost.Run` and `UiServerOptions.SourceDirectoriesOf`.
  - Android with `TrimMode=full` removes `DebuggableAttribute` (`IsDevelopmentRun`, `Run`).
  - Effect: a trimmed mobile build cannot see its demo flag or its Debug/Release state from attributes. NativeAOT does
    not trim attributes and shows none of this.

## Build findings for M12.1's heads

- **Leave out the engine's desktop-only files.**
  - Mobile apps must exclude `steamworks/{win64,posix}/` and the engine's `runtimes/` natives.
  - The two Steamworks shims share one assembly name, which crashes iOS's `PrepareAssemblies` ("Sequence contains more
    than one matching element").
  - The Windows natives in `runtimes/` are `.dll` files, which the iOS SDK treats as assemblies.
  - Filter on the engine's own `runtimes/` path, never on the folder name: the .NET runtime pack's natives live under a
    `runtimes/` folder too.
- **`PublishAot` belongs to the head only.** As a global property it reaches the `net11.0` libraries, which fails with
  NETSDK1203 for `iossimulator-arm64`. This is the same reason `build/MainframeGame.props` sets it per game project.
- **SoundFlow 1.4.1 ships `miniaudio.framework` for ios-arm64 (device) only.** The simulator RID falls back to it, and
  the link fails, so the spike drops it on the simulator (audio then uses the null device). S4 decides the iOS audio
  native.
- **APK assets are not files.** The spike copied the project out of the APK on first launch (192–294 ms). M12.1 reads
  them through an `IContentSource`.
- **Put the project at the app root, as exports do.** A project in a subfolder of the app needs both
  `ContentPaths.ProjectDirectory` and `AssetDatabase.Current` pointed at it.
- **Measure process start without `Process.StartTime`.** It is unsupported on iOS (CA1416, `PlatformNotSupportedException`).
  - iOS: `sysctl` `KERN_PROC_PID` (`kp_proc.p_starttime`).
  - Android: `Process.StartUptimeMillis`.
  - The proposal's `EngineStartup` markers use the same sources.

## Decision

- **iOS release: NativeAOT.**
  - It is supported, 24 MB smaller in the spike (59 MB vs 83 MB), starts faster, and needs no interpreter on the device.
  - Its warnings are the desktop NativeAOT set, minus Facepunch.
  - Debug and editor deploys use what `dotnet build` produces: CoreCLR.
- **Android release: CoreCLR.**
  - It is the SDK's supported default: ReadyToRun and trimming, with `TrimMode=full` from the start, since the only
    warnings are Silk's and the engine's IL2045.
  - NativeAOT is an opt-in through the export preset's `nativeAot` key (as on desktop) while XA1040 calls it a preview.
    On the emulator it saved 8 MB and about 150 ms to `OnCreate`.
  - Debug deploys use JIT with fast deployment.
- **M12.1 removes the engine's IL2045:** the demo flag and the development-run check stop depending on attributes that
  mobile trimming removes. One option is a generator-emitted value, as with the pack key
  ([ADR 0240](0240-committed-pack-key.md)); the other is an AppContext switch. `SourceDirectoriesOf` is desktop-only
  (hot reload).

## Ruled out

- **Mono on either platform:** removed in .NET 11 (NETSDK1242).
- **NativeAOT as Android's default:** the SDK still calls it a preview (XA1040).
- **`MobileAggressiveAttributeTrimming=false`** to keep the attributes: it would bloat every CoreCLR app to work around
  four engine reads.

## Revisit when

- The iPhone runs the bench (S1/S7): if CoreCLR's interpreter makes Debug device builds unusable, debug deploys switch to
  NativeAOT.
- Android NativeAOT leaves preview (XA1040 goes away): compare again for the default.
- S1's SDL host exists: measure the startup budget (tap → first presented frame) and the frame time with the GPU.

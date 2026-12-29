# Current state — mainframe-engine

What is true and slow-changing. Only a state sync edits this file (`.agents/workflow.md#state-sync`, ADR 0280):
changes merged since then are in `just state-pending`.

- **What changed lately:** `git log` and the merged PRs (`gh pr list --state merged`); older history in
  `progress-log.md`.
- **What is open:** `gh pr list`; branches are `feature/<slug>` and `fix/<slug>`.
- **What is done, per feature:** the status column of `docs/milestones.md` (✅/🚧/⬜, with what remains and what waits
  on the owner); how each works: `docs/<area>/`; why: `memory/decisions/`.

## What exists

- **2.0 is an ECS:** entities, components and systems; there are no nodes (`docs/engine/ecs.md`). The 1.x node types
  live on as data in `Tools/MainframeEngine.Upgrade` (ADR 0403), for `mfe scene upgrade` and the render tests.
- **2.0.0 is released** (2026-12-30): four packages on nuget.org, the Demo on the GitHub release.
- **Milestones:** M0–M10, 2.0, Demo & polish and most of the gameplay toolkit's milestones (G rows, ADR 0283) are done
  (`docs/milestones.md`).
- **Engine** (`MainframeEngine`, .NET 11; it asks for Vulkan 1.4 and runs on 1.2, ADR 0456; MoltenVK bundled on macOS,
  SDL2 windowing via Silk.NET 2.23): the subsystem map is the structure map in `docs/engine/architecture-overview.md`.
- **Editor:** in `Mainframe-Games/mainframe-editor` (ADR 0289), frozen (ADR 0291). It stays on engine 1.3 and does not
  open 2.0 projects. Edit mode (F9) and Studio, inside a game's Debug builds, replace its Game and Music modes.
- **Showcases:** the Demo is here; the Forest (ADR 0209) and Neon (ADR 0218) are in `mainframe-engine-showcase`, on a 1.x
  engine.
- **Version:** git tags only; `MainframeEngineVersion` stamps the engine (the editor has its own version line in its
  repo). `publish.yml` releases the NuGet packages
  `MainframeEngine`, `.SteamAudio`, `.Studio` and `.Templates`, and the Demo zip.
- **Audio:** emitters are virtual and share the voices of their bus (ADR 0415). Impacts, scrapes and granular beds are
  synthesized from fitted tones or recordings; ZzFX is gone (ADR 0304). Steam Audio is a package of its own (ADR 0422).
- **Rendering:** set 0 binding 2 is a cube array (the sky, then reflection probes, ADR 0307), 11 the clustered lights,
  12 the cloud field; per-shader global parameters sit in the material set (ADR 0308).
- **Lights:** unshadowed omni/spot lights are clustered (16×9×24 froxels, CPU-binned; ADR 0306); the lights UBO holds
  the shadow casters. Omni/spot lights default to `CastsShadows = false` (directional true; v1 scenes migrate).
- **Procedural locomotion (G1g):** walkers update as a crowd on the job workers with a level of detail; those that can
  fall update on their own. Motion matching supports 100STYLE, which games download (none is shipped).
- **Large worlds:** `WorldCell` plus offset (ADR 0323), a render origin, streaming in cells (ADR 0411), physics around
  the player (ADR 0412). `GpuCulling` and `OcclusionCulling` are off by default.
- **Land and water:** terrain is made from recipes (`mfe terrain`), whole or in tiles as a `TerrainWorld` (ADRs 0446, 0447, 0452,
  0453); `Surf` simulates the water's edge on it (ADR 0449). Far trees can be voxels (ADR 0443).
- **Bounced light and upscaling:** `VoxelGi` (ADR 0448), screen-space GI (ADR 0444), DLSS on Linux (ADR 0445; NVIDIA's files
  are not in the repo or the package). All are off by default.
- **The standard humanoid** of the Demo is the scaffold dummy (ADR 0455).
- **Time is double:** delta times and clocks, with `Vector2D` and `Vector3D` for positions far out (ADR 0457, MF2015).
- **Seeded runs and replay:** `--seed` feeds `GameRandom` (MF2001 warns on unseeded `Random`); `.mfinput` record
  and replay (`--record-input`, `--replay-input`), `--screenshot-at`, `--watch` (`docs/input/input-replay.md`).
- **Upgrading:** `mfe upgrade --to 2.0` and `verify`, `Examples/UpgradeSample/v1` and `v2`, `docs/upgrade/2.0`.
- **Tools in Debug builds only:** `MainframeEngine.DevTools` (edit mode, debug link, code reload) and Studio.
- **API compatibility:** `just pack` validates the package against v2.0.0 (`CompatibilitySuppressions.xml`); a PR that
  edits it or a format fixture fills in "Upgrade impact" (`build/upgrade-impact.sh`).
- **Particles:** `GpuParticles3D`/`2D` run on the GPU by default; `SimulationTarget.Cpu` is for readback and headless.
- **Solution:** `MainframeEngine.slnx` (no `.sln`). Everything local goes through `just` (see AGENTS.md).
- **Tests:** thousands of engine and Demo unit tests (editor and video tests are in the editor repo); ~200 render tests
  (goldens `moltenvk` + `lavapipe`, validation gate, 0-B allocation gate); benchmarks with `baseline.json`; QA scripts
  `just qa`, `qa-settings`. Lavapipe runs locally in Docker: `just render-tests-linux`.
- **CI:** `ci.yml` (build-test ×3 OS, format, shaders, render-tests on lavapipe, template smoke, a NativeAOT export per
  OS through `build/template-smoke.sh` with `NATIVE_AOT=1 HEADLESS_ONLY=1`, `ci-success`), `publish.yml`,
  `natives.yml`. Jobs fetch only the LFS files they need. Actions minutes are scarce: run things locally first.
- **Workflow:** Mainframe workflow v1.0.0 (ADR 0233): `.agents/workflow.md`, `mf-*` skills, `check.sh` in CI.

## Known gotchas

- Inside `namespace MainframeEngine` the engine's `Animation` (ADR 0207) shadows `Spine.Animation`: qualify Spine's.
- Silk.NET's Assimp key structs do not match the bundled native library's size; read keys through `ModelImporter`'s
  detected stride.
- macOS: SDL and Silk.NET must bind the SAME Vulkan library — `VulkanLoaderBootstrap` enforces it; never call a bare
  `Vk.GetApi()`, take `Vk` from `IVulkanContext`.
- macOS HiDPI: use `Engine.FramebufferSize` (pixels), not window sizes (points).
- macOS: render tests, `just qa*` and the packaged editor need the display awake (`caffeinate -u -t 3000 &`).
- A rendering change re-records both golden sets (`moltenvk` needs a Mac: #157 and #164 left it stale), and scene
  self-checks must hold at the Mac's 640×480 as well as CI's 320×240.
- slangc depfiles name real paths (`/private/var`).
- Linux: Silk's resolver doesn't probe `runtimes/linux-x64/native` on distro RIDs — `SilkNativeResolver.Install()`
  (Engine ctor) fixes it; call it before Silk native use without an Engine.
- Per-frame GPU resources keyed by `IVulkanContext.FrameSlot`; GPU memory only via `GpuAllocator`/`GpuBuffer`/
  `GpuImage`/`GpuTexture`, uploads via `UploadQueue`, frees via `DeletionQueue` (no Queue/DeviceWaitIdle).
- End every `RenderTarget` pass with `RenderTarget.End` (MoltenVK ignores render-pass external dependencies).
- Keep the default UNORM swapchain (MoltenVK mutable-format sRGB views go stale).
- `ShadowSystem.RenderShadows` once per frame; comparison samplers are immutable (MoltenVK).
- Shader limits only in `Assets/Shaders/limits.json`; after shader edits `just shaders` (commit `.spv` + `shaders.lock`).
- Projects that declare components, systems or resources need the generator.
- Physics: Jolt and Box2D calls stay in `Src/Physics`; Jolt through the in-house
  `mfjolt` library (`Native/Jolt`).
- Box2D worlds are process-global (`SerialBox2D` test collection); render tests use `PhysicsSettings3D.Deterministic`.
- x64 vs arm64 floats differ after contact (lavapipe vs moltenvk).
- RmlUi and `Tr` are process-global (`SerialRmlUi`, `LocalizationState` collections). `Tr` takes literals only.
- A lambda capturing a local allocates at method entry, even on an early return: per-frame code uses method groups.
- Code reload keeps the world and swaps the assemblies: no game objects or types in static fields outside the game.
- Allocation gates: render host runs `DOTNET_TieredCompilation=0`; unit gates use `AllocationGate.SmallestWindow`;
  in-process transports use a private packet pool (never `ArrayPool.Shared` in per-frame code that tests share).
- Allocation gates read the job workers too: `Jobs` work must not allocate; workers warm up at start (a first
  `Monitor.Wait` allocates 384 B on .NET 11). A namespace named `Jobs` hides the `Jobs` class.
- The terrain splat fragment stage is at 16 sampled images (the Android baseline limit).
- CI builds (`CI=true` → `ContinuousIntegrationBuild`) map `[CallerFilePath]` to `/_/…` in engine/editor assemblies
  (test projects opt out): features that open source files only work in local builds. Lavapipe goldens come from such
  builds (no Output source-link icons).
- Per-frame formatting: never interpolate enums, and prefer `int.TryFormat` over interpolated handlers in code that
  must not allocate in a busy process (tier-0 `AppendFormatted<T>` boxes).
- Docker Linux tests (`just test-linux` / `just render-tests-linux`): one shared build volume, one run at a time (a
  second waits), synced by content, testing the committed `.spv`; a Rosetta stall on a Mac is retried once.
- Game shaders (ADR 0237): after editing a `.slang` surface shader `just canvas-shaders <folder>`, commit its `.spv`,
  `.layout.json` and `.mfspvlock`; defaults are literals, matrices `mul(v, M)`; no `#line`, so no slangc `-obfuscate` crash.
- Benchmarks: compare only on the machine that recorded `baseline.json` (MacBook, Apple M5), and only when it is
  quiet (parallel builds/agents skew results by 10–15 %).
- Steam: Facepunch.Steamworks 2.4.1 (vendored) behind the `MainframeEngine.Steamworks` shim (Win64/Posix builds,
  `SteamworksLoader` picks this OS's); Valve's `steam_api` natives ship in `runtimes/`.

## Next steps

Priorities, not a feature list: what remains inside each milestone is its rows in `docs/milestones.md`.

1. The Forest frame budget and the owner's sign-offs (G8e), work in `mainframe-engine-showcase`: a quiet-machine
   `forest-bench` at 1440p and an RTX 3060 run, then GPU culling for trees.
2. The gameplay toolkit's open rows (the 🚧 and ⬜ G milestones in `docs/milestones.md`), owner-pending ones first;
   rows the owner does not need become ⏭ skipped.
3. After the 2.0 release: DLSS on Windows (#674), terrain leftovers (#723), and the games' ports.
4. M11 — backend-neutral GPU API + D3D12 + WebGPU (`docs/proposals/rendering-backend-abstraction.md`).
5. M12 — mobile core, Android + iOS (`docs/proposals/mobile.md`, ADR 0100; spikes M12.0 first; M12.6's AOT work
   builds on G19 phase 4's NativeAOT exports, ADR 0259); follow the
   mobile-ready plumbing checklist in `memory/context/lane-agent-brief.md` in any lane meanwhile.
6. M13 — mobile platform services (`docs/proposals/mobile-services.md`).

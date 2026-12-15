# Plan: Dependency upgrades with a concrete gain

**Status:** in progress. Steps 3 and 4 shipped together in one PR on 2026-12-16. Steps 1, 2 and 5 wait for the
owner (the SDK install) or the next natives rebuild.
**Docs:** [Physics](../../docs/design/physics.md), [Physics joints](../../docs/design/physics-joints.md),
[Audio](../../docs/design/audio.md), [Natives](../../docs/design/natives.md),
[Shaders](../../docs/design/shaders.md), [ADR 0030](../decisions/0030-soundflow-audio-backend.md) (SoundFlow pinned
exactly), [ADR 0234](../decisions/0234-engine-owned-jitter2-constraints.md) (the engine's own Jitter2 constraints)
**Started:** 2026-12-15

## Goal

Every engine dependency with a concrete gain (performance, correctness, rendering quality, boot time or Metal feature
set) runs its latest stable version. Each upgrade has its own PR and passes the gates with no golden change, or with
the change inspected and explained. The owner's standing rule (2026-12-15): upgrades need no question, but they must
be clean.

## Not in scope

- Moving from SDL2 to SDL3, and any move away from Silk.NET. Both are planned for later as G21f
  ([PR #282](https://github.com/Mainframe-Games/mainframe-engine/pull/282), `docs/design/future/speed-and-image-quality.md`).
- New packages, and vendoring `libMoltenVK.dylib` outside Silk.NET. Either one needs a discussion first.
- Upgrades that are churn (see the audit below): Clipper2 2.0, Roslyn 5.13, patch releases of the test tooling.

## Audit (2026-12-15, main at `cef9ab58`)

| Dependency | Current | Latest stable | Decision | Gain |
|---|---|---|---|---|
| Vulkan SDK on the Mac (loader, validation layers, slangc, MoltenVK ICD) | 1.4.341.1 (MoltenVK 1.4.1, slangc 2026.1-52) | 1.4.363.1 (Sept 2026; MoltenVK 1.4.2, Slang ≈ 2026.16 + 119 commits) | Upgrade (step 1) | MoltenVK 1.4.2 fixes channel corruption on Apple Silicon for colour targets used as transfer sources, stale cached Metal textures, 1×1 drawables after swapchain recreation, and encodes subpass-dependency barriers. It adds `VK_EXT_sampler_filter_minmax` on Apple10 GPUs (M5), which a min/max depth pyramid needs. Newer validation layers |
| Slang (`slangc`; CI `SLANG_VERSION`) | 2026.1 in CI, 2026.1-52 on the Mac | 2026.24 | Follow the SDK (step 2) | Local and CI stay on one compiler. CI only compiles and validates; it does not compare bytes, so a newer local compiler is safe until a shader uses newer syntax |
| MoltenVK in shipped games (`Silk.NET.MoltenVK.Native`) | 2.23.0, MoltenVK 1.4.1 | 2.23.0 | Skip | No newer package exists (Silk.NET 3.0 is unreleased). 1.4.2 would mean vendoring the dylib, which is out of scope |
| Silk.NET (all packages) | 2.23.0 | 2.23.0 | Already latest | — |
| SDL2 (`Ultz.Native.SDL` through Silk.NET.SDL) | 2.32.10 | 2.32.10, the last SDL2 | Already latest | Window creation takes 365 ms, but a newer version would not fix that |
| SoundFlow | 1.4.1 | 1.4.2 | Upgrade (step 3) | MP3 streams through `MiniAudioFileDecoder` get seek points, so seeks and loops no longer binary-search the whole file. A fix for the relative seek offset in the decoder callback, so seeks land where asked. Seek targets clamped. `Length` no longer under-reports |
| Jitter2 | 2.9.0 | 2.15.1 | Upgrade (step 4) | Lock-free graph-colouring solver with SIMD contacts (2.15; upstream says Deterministic mode is several times faster), solver prefetch (2.11), cheaper broadphase (2.15.1), swept CCD in place of speculative contacts (2.13), exact EPA, better GJK precision, rolling and stale-normal fixes |
| Box2D.NET | 3.1.654 | 3.1.654 | Already latest | — |
| Clipper2 | 1.5.4 | 2.0.1 | Skip | A major version. It adds triangulation; no speed or correctness claim for the booleans and offsets the engine uses |
| DotRecast.Recast / Detour | 2026.3.1 | 2026.3.1 | Already latest | — |
| ENet-CSharp (package and `Native/ENet` submodule) | 2.4.8 | 2.4.8 | Already latest | — |
| GetText.NET | 10.0.1 | 10.0.1 (11.x are RC) | Keep | — |
| NVorbis | 0.10.5 | 0.10.5 (1.0 is RC) | Keep | — |
| StbImageSharp | 2.30.16 | 2.30.16 | Already latest | — |
| Microsoft.CodeAnalysis.CSharp (generator) | 5.9.0 | 5.13.0 | Skip | It would raise the compiler (SDK) floor for every game, with no generator gain |
| xunit.v3, runner, Test.Sdk, coverlet, BenchmarkDotNet | 4.0.1, 4.0.0, 18.10.1, 10.1.0, 0.15.8 | 4.0.4, 4.0.2, 18.13.0, 10.1.1, 0.15.8 | Skip | Patch releases with nothing that changes our runs |
| RmlUi (`Native/RmlUi`) | 6.3 | 6.3 | Already latest | — |
| FreeType (`Native/RmlUi`) | 2.14.3 | 2.15.0 | Upgrade with the next natives rebuild (step 5) | Faster anti-aliased rasteriser above 40 ppem (HiDPI headings) and security fixes (CVE-2026-95512). Games load only their own fonts, and a rebuild costs a `natives.yml` run on three OSes, so it rides along with the next one |
| ThorVG (`Native/Svg`, Godot's vendored copy) | 1.0.3 | 1.1.4 | Upgrade with the next natives rebuild (step 5) | CPU rasteriser speed-ups: NEON downscaling, task dependencies (+25 %), Bézier segments counted without allocating. SVGs are rasterised once at load, a few ms |
| meshoptimizer (`Native/MeshOpt`) | 1.3 | 1.3 | Already latest | — |

## Steps

Each upgrade is its own PR, merged one at a time. Run the render tests only when no other session is running them
(`pgrep -fl RenderTests`). Gates for every PR: `just build`, Release `-warnaserror -p:CompileShaders=false`,
`just test`, `dotnet test Examples/Demo/Demo.slnx`, `just test-render` (no golden change, or inspected and explained),
`just format-check`, `just shaders-check`, `just workflow-check`, `just bench-allocations`, `just template-smoke-aot`.
Turn on Auto-fix for each PR.

- [ ] 1. **Owner:** install Vulkan SDK 1.4.363.1 on the Mac. It needs `sudo` for the `/usr/local` part, which the
  engine's loader probe reads first. Verified by: `vulkaninfo --summary` shows `Vulkan Instance Version: 1.4.363` and
  MoltenVK `driverInfo = 1.4.2`; `slangc -v` prints the SDK's version. Commands:

  ```bash
  cd ~/Downloads && curl -LO https://sdk.lunarg.com/sdk/download/1.4.363.1/mac/vulkansdk-macos-1.4.363.1.zip
  unzip -q vulkansdk-macos-1.4.363.1.zip
  sudo ./vulkansdk-macOS-1.4.363.1.app/Contents/MacOS/vulkansdk-macOS-1.4.363.1 --root ~/VulkanSDK/1.4.363.1 --accept-licenses --default-answer --confirm-command install com.lunarg.vulkan.core com.lunarg.vulkan.usr
  ```

- [ ] 2. **Shaders: Slang from Vulkan SDK 1.4.363.1.** `just shaders` with the new `slangc` re-emits every `.spv` and
  rewrites `shaders.lock`. Set CI's `SLANG_VERSION` and `SLANG_SHA256` in `.github/workflows/ci.yml` to the first
  Slang release at or past the SDK's compiler (2026.17 or newer; 2026.24 is the latest). Run `just canvas-shaders` for
  the surface shaders as well. Verified by: `just shaders-check`, and `just test-render` with every golden unchanged,
  with MoltenVK 1.4.2 underneath. A changed golden is inspected and its cause named in the PR: a MoltenVK fix or
  Slang codegen.
- [x] 3. **Audio: SoundFlow 1.4.2.** Bump `[1.4.1]` to `[1.4.2]` in `Directory.Packages.props`, and update the version in
  `THIRD_PARTY_NOTICES.md` (three places), `AGENTS.md` and `docs/design/audio.md`. No code changes: the breaking
  renames (`DeviceSwitcher`, `OnAudioProcessed`) are not used. Verified by: the gates. A draft dated 2026-12-15 passed
  everything except the render tests, which were not run (local branch `feature/soundflow-1.4.2`, commit `9c1704d7`).
- [x] 4. **Physics: Jitter2 2.15.1.** Verified by: the gates, the physics goldens
  (`physics_frame0030/0150`, `physics-debug_frame0150`, `physics-joints_frame0090`) inspected if they move, and
  `just bench '*PhysicsBenchmarks*'` / `'*JointBenchmarks*'` before and after on the reference Mac, with the numbers in
  the PR. A draft dated 2026-12-15 (local branch `feature/jitter2-2.15`, commit `515d4e2f`, worktree
  `.claude/worktrees/jitter2-upgrade`) built clean and passed 4073 engine tests and 147 Demo tests. The render tests
  and benchmarks were not run. Its changes:
  - The custom constraints (`SixDofLinear*`, `SixDofAngular*`, `PoseDrive`) take `in TimeStep` instead of `float idt`.
    They keep 2.9's whole-step convention: `InverseStepDt` for softness and bias, and `StepDt` for force caps and
    `SoftRow` spring coefficients. The active ragdoll and the 6-DOF drives were tuned on it at 2 substeps, and at 1
    substep the two conventions are the same. Jitter2's built-in constraints moved to the substep's dt in 2.10, so
    joints built on them behave differently above 1 substep. That is Jitter2's own fix.
  - They write velocities only to dynamic bodies, as Jitter2's constraints now do: the colour-parallel solver shares
    static and kinematic bodies between threads.
  - `RigidBody3D.Ccd` sets `EnableCcd`, because speculative contacts were removed in 2.13. The hinge motor sets
    `MaximumTorque`, because `MaximumForce` is obsolete.
  - `SphereContactFilter` is unchanged, apart from its comments. The filter contract and the normal direction (A to B)
    are the same in 2.15, and the filter now sees overlaps only.
  - The `ConstraintData` header layout is unchanged (checked against 2.15.1's source), and so are the default
    softness and bias constants.
  - Demo test `ACrateOnTheSignBreaksItsWeld` throws the crate at the board (4 m/s, 1.2 m away). It no longer drops the
    crate onto the static arm, where it tipped off one side or the other on a numerical tie: it hit the board under
    2.9, missed it under 2.15, and missed under both versions 0.2 m to either side. The thrown crate peaks the weld at
    371 N under 2.9 and 368 N under 2.15, within 1.5 % at 3–8 m/s.
  - Docs: `physics.md` (version, CCD), `physics-joints.md` (the timing convention), `AGENTS.md`, and the
    `PhysicsServer3D` summary. The state file's gotcha about the constraint header goes in the PR's State changes.
- [ ] 5. **Natives: FreeType 2.15.0 and ThorVG 1.1.4**, with the next `natives.yml` rebuild for any other reason.
  For ThorVG, re-apply the patches in `Native/Svg/thorvg/patches`. Verified by: `Native/natives-lock.sh verify`, the
  `mfrmlui` and `mfsvg` smoke tests, and `just test-render`. UI text and SVG icon goldens are expected to stay the
  same; any that move are inspected.

## Done when

- `Directory.Packages.props` on `main` pins SoundFlow `[1.4.2]` and Jitter2 `2.15.1`.
- `vulkaninfo --summary` on the reference Mac reports MoltenVK 1.4.2, and `shaders.lock`'s second line names the
  SDK's `slangc`. CI's `SLANG_VERSION` is a release at or past it.
- Each of those PRs is merged with `ci-success` green and lists its gate results. Any changed golden has a named cause.
- `Native/natives.lock` names FreeType `VER-2-15-0` and ThorVG 1.1.4, or the step is struck through with a reason.

## Open questions

- Should shipped games get MoltenVK 1.4.2 before Silk.NET 3.0 by vendoring `libMoltenVK.dylib`? This is the owner's
  call, and it is part of G21f.

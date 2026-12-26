# Mainframe Engine — Documentation

How Mainframe Engine works, one folder per part of the engine: open [Audio](audio/README.md),
[Rendering](rendering/README.md) or [Physics](physics/README.md) to see how the engine handles it. Each area starts
with an overview and links to its pages, which describe the engine exactly as it exists in the code today (including
its known bugs). [Proposals](#proposals) are designs for work that is not built yet. [`milestones.md`](milestones.md)
ties the two together.

> Status: 2.0, the release that moves from nodes to entities; M11–M13 are proposals. When code changes, update the matching
> doc and its *Known issues* section in the same commit.

## Start here

| Doc | What it covers |
|---|---|
| [Getting started](getting-started.md) | Build from source, make a game, a tour of the code, tests and releases |
| [Milestones](milestones.md) | Roadmap: what is done ✅, what is next, links to every design doc |
| [Architecture overview](engine/architecture-overview.md) | Layers, assemblies, dependencies, who owns what |
| [Engine lifecycle](engine/engine-lifecycle.md) | Startup, the per-frame loop, shutdown |

## Areas

Every area is a folder with a `README.md` (its overview) and one page per topic.

| Area | What is in it |
|---|---|
| [2D](2d/README.md) | The canvas, sprites, tile maps and Spine |
| [Animation](animation/README.md) | Clips, skinning, humanoid rigs, procedural locomotion and motion matching |
| [Assets](assets/README.md) | Importers, scene and resource files, packs and texture compression |
| [Audio](audio/README.md) | The audio server, buses, emitters and adaptive music |
| [Engine core](engine/README.md) | Architecture, the frame loop, the ECS and the scene tree, projects and jobs |
| [Export and platforms](export/README.md) | Exporting games, the NuGet package, native libraries, builds and releases |
| [Input](input/README.md) | Input events, actions and cameras |
| [Localization](localization/README.md) | Translations, catalogs and the `mf-l10n` tool |
| [Math](math/README.md) | Value types and the coordinate, depth and colour conventions |
| [Navigation](navigation/README.md) | Pathfinding on grids and navigation meshes, agents, avoidance and paths |
| [Networking](networking/README.md) | Messages, transports, replication and Steam |
| [Physics](physics/README.md) | 2D and 3D bodies, shapes, queries, joints and ragdolls |
| [Rendering](rendering/README.md) | The Vulkan renderer, materials, lighting, shadows, sky, post-processing and particles |
| [Shaders](shaders/README.md) | Slang shaders, surface shaders and compute |
| [Tools and debugging](tools/README.md) | The developer overlay, profiler, recording, crash reports, testing and the Demo |
| [Upgrading](upgrade/README.md) | Moving a game to the next engine version: `mfe upgrade`, the 2.0 guide and its `MF2xxx` diagnostics |
| [User interface](ui/README.md) | Game UI with RmlUi and UI in the 3D world |
| [Terrain and worlds](worlds/README.md) | Terrain, water and procedural trees |

## Proposals

Located in [`proposals/`](proposals/); each area's overview lists the ones that belong to it. Each one has: Problem · Goals / Non-goals ·
Proposed design · Diagram · Task list · Open questions. See [milestones.md](milestones.md) for order.

| Proposal | Milestone |
|---|---|
| [Rendering backend abstraction (D3D12, WebGPU)](proposals/rendering-backend-abstraction.md) | M11 |
| [Mobile core (Android + iOS)](proposals/mobile.md): platform layer, lifecycle and safe areas, TBDR rendering and quality tiers, touch/gestures/virtual controls, ASTC/KTX2 asset cooking, AOT and size budgets, editor deploy and live preview, store pipeline | M12 |
| [Mobile platform services](proposals/mobile-services.md): IAP, achievements/leaderboards/cloud saves, consent + ads, notifications, analytics/crash reporting via `mfplatform` shims | M13 |
| [Consoles (PS5 + Xbox Series)](proposals/consoles.md): public readiness (M11 shaped for D3D12 and a console API, NativeAOT, platform seams, console-ready checklist), private ports after program access | — |
| [Terrain](proposals/terrain.md): `Terrain`, Faceted and Realistic profiles, Terrain dock, `MultiMesh` scatter | G8a |
| [Terrain generation](proposals/terrain-generation.md): recipes, erosion, rivers and surfaces from a simulation, `mfe terrain` | — |
| [Procedural trees](worlds/procedural-trees.md): Ez Tree port, LowPoly and Realistic styles, wind, impostors | G8b |
| [Water](proposals/water.md): ponds and lakes, `River` streams, `WaterMaterial3D`, open ocean G8c.12 | G8c |
| [A beach that simulates its water and sand](proposals/beach-simulation-demo.md): a demo with a shallow-water grid, wet sand and floating bodies | — |
| [DLSS upscaling for RTX cards](proposals/dlss.md): a hook for upscalers and the opt-in package `MainframeEngine.Dlss`, with TAAU everywhere else | — |
| [Forest visual quality](https://github.com/Mainframe-Games/mainframe-engine-showcase/blob/main/docs/tools/forest.md#visual-quality-g8e): the Unreal look in eight phases (probe GI, shadows, volumetrics, post, Ez Tree foliage, water, art, upscaling) | G8e |
| [2D skeletal animation](proposals/skeleton-2d.md): engine-owned Spine-style rigs and clips, compute skinning, Spine JSON import · [Skeleton editor](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/future/skeleton-2d-editor.md) (editor repo) · [Animation graph](proposals/animation-graph.md) | G17 |

## Conventions

- **One topic per file, in the folder of its engine area.** Cross-link instead of duplicating. A new page is added to
  its area's `README.md`; a new area is a new folder with a `README.md` (the [docs site](tools/docs-site.md) gives it a
  sidebar section).
- **Diagrams:** Mermaid for graphs embedded in markdown (sequence, class, flow, gantt).
  SVG in [`images/`](images/) for detailed graphics (memory layouts, descriptor tables, timelines,
  coordinate spaces). SVGs carry an opaque light background so they read on dark themes too. In a
  `sequenceDiagram`, write `#59;` for a `;` in message text (a bare `;` ends the statement).
- **Source links** are relative (`../../MainframeEngine/Src/...`) so they work on GitHub and in IDEs; the
  [docs site](tools/docs-site.md) rewrites them to GitHub URLs.
- **Known issues** cite `file:line` at the snapshot commit. Issues found by reading code but not
  reproduced at runtime are marked *(inferred)*.
- **Status legend** (milestones): ✅ done · 🚧 in progress · ⬜ planned.

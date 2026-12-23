# ECS comparison

2.0 keeps the engine's own ECS ([ecs.md](ecs.md)). The condition was that it stays within 20% of
[Friflo.Engine.ECS](https://github.com/friflo/Friflo.Engine.ECS) for iteration and structural changes on the M5
([ECS migration](../proposals/ecs-migration.md), issue #359, ADR 0322). [Arch](https://github.com/genaray/Arch) ran beside them
as a second reference.

## Results

MacBook Pro M5 (10 cores, mains power, .NET 11.0.1, 100 rounds, 2026-12-23), medians in microseconds:

| Case | Mainframe | Friflo 3.6.0 | Arch 3.2.0 | Mainframe / Friflo | The same, NativeAOT |
|---|---|---|---|---|---|
| Iterate 1 component, 100k | 23.7 | 24.4 | 24.8 | 0.97 | 0.96 |
| Iterate 2 components, 100k | 24.0 | 23.8 | 26.6 | 1.01 | 1.03 |
| Iterate 3 components, 100k | 27.6 | 27.0 | 34.2 | 1.02 | 1.04 |
| Iterate 2 components, 100k in 4 archetypes | 25.1 | 24.1 | 27.3 | 1.04 | 1.04 |
| Iterate 2 components, 1M | 249.9 | 241.7 | 291.8 | 1.03 | 1.04 |
| Read by handle, shuffled, 100k | 316.6 | 339.5 | 484.2 | 0.93 | 0.72 |
| Create 100k with 1 component, new world | 565.7 | 1079.9 | 1065.3 | 0.52 | 0.44 |
| Create 100k with 3 components, new world | 685.6 | 1142.6 | 1160.2 | 0.60 | 0.51 |
| Create 100k with 3 components, warm world | 546.2 | 848.9 | 1071.5 | 0.64 | 0.51 |
| Delete 100k with 3 components | 455.1 | 1028.3 | 1250.1 | 0.44 | 0.51 |
| Add a component to 100k | 908.4 | 1043.5 | 1946.0 | 0.87 | 0.97 |
| Remove a component from 100k | 865.1 | 936.2 | 1828.0 | 0.92 | 0.94 |

A second pair of runs right after gave the same picture: 0.42 to 1.05 under the JIT, 0.44 to 1.06 under NativeAOT. Creating
entities in a new world allocates managed memory for the entity table in all three; everything else allocates nothing.

## How it was measured

- All three ran the same component types and, for iteration, the same loop over each library's own spans. A difference is
  storage and query overhead, not the loop. The loops were methods of their own that are never inlined: inlined into a
  `foreach` with a `finally`, as ours has, the same loop compiles about 15% slower on an M5. Generated systems have no such
  `finally`.
- The libraries took turns inside each round and the order rotated, so heat and background load hit all of them.
- One thread. Jobs are measured by `JobBenchmarks` and `EcsBenchmarks` (`just bench`).
- "New world" includes growing the storage. "Warm world" creates entities where others were deleted, as a running game does.

The program is not in the repository any more. It is `Tests/MainframeEngine.EcsComparison` at commit `fad77fc`
(`just bench-ecs`, `just bench-ecs-aot`).

## What the measurements changed

- **Chunk size.** In 16 KB chunks, loops over 2 and 3 components took 1.17 to 1.30 times Friflo's time for 100k entities and
  1.38 to 1.70 for 1M. Large archetypes now use 128 KB chunks (ADR 0324).
- **Moves between archetypes.** The step between two archetypes keeps the exact columns to copy, and `Add` and `Remove` look
  it up once. Removing a component went from 1.15 to 1.27 down to 0.92 to 0.96.
- **Typed `Spawn` and `Query`** look their archetypes up once per world.
- **Allocation.** Queries over two or more components allocated 48 bytes a call under NativeAOT, in `Span.Sort`. They
  allocate nothing now, and the template smoke checks it.

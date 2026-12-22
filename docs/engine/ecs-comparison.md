# ECS comparison

The engine's own ECS ([ecs.md](ecs.md)) has to stay within 20% of [Friflo.Engine.ECS](https://github.com/friflo/Friflo.Engine.ECS)
for iteration and structural changes on the M5. If it cannot, 2.0 adopts Friflo behind the same `[System]` generator
([ECS migration](../proposals/ecs-migration.md), issue #359). [Arch](https://github.com/genaray/Arch) runs beside them as
a second reference.

```bash
just bench-ecs        # 200 rounds; a quiet machine, on mains power
just bench-ecs 40     # a quick look
just bench-ecs-aot    # the same program published as NativeAOT
```

`Tests/MainframeEngine.EcsComparison` prints a Markdown table of medians. It is not in `MainframeEngine.slnx`, and it is
the only project that references the two packages: the engine does not.

## How it measures

- All three run the same component types and, for iteration, the same loop over each library's own spans. A difference is
  storage and query overhead, not the loop.
- The libraries take turns inside each round and the order rotates, so heat and background load hit all of them.
- One thread. Jobs are measured by `JobBenchmarks` and `EcsBenchmarks` (`just bench`).
- "New world" includes growing the storage. "Warm world" creates entities where others were deleted, as a running game does.
- The last column is managed bytes allocated per run, for Mainframe, Friflo and Arch.

## Results

Cloud machine (4 shared vCPUs, x64, .NET 11.0.1, 60 rounds, 2026-12-23), medians in microseconds. The machine is noisy and
these do not decide anything; the M5's do.

| Case | Mainframe | Friflo 3.6.0 | Arch 3.2.0 | Mainframe / Friflo | The same, NativeAOT |
|---|---|---|---|---|---|
| Iterate 1 component, 100k | 47.2 | 46.1 | 42.5 | 1.02 | 1.05 |
| Iterate 2 components, 100k | 46.1 | 42.6 | 38.3 | 1.08 | 1.06 |
| Iterate 3 components, 100k | 77.0 | 71.2 | 68.9 | 1.08 | 1.13 |
| Iterate 2 components, 100k in 4 archetypes | 65.3 | 59.3 | 54.7 | 1.10 | 1.07 |
| Iterate 2 components, 1M | 847.3 | 819.6 | 859.5 | 1.03 | 1.23 |
| Read by handle, shuffled, 100k | 1304.9 | 1532.7 | 1852.7 | 0.85 | 0.93 |
| Create 100k with 1 component, new world | 2639.8 | 5228.0 | 3137.3 | 0.50 | 0.44 |
| Create 100k with 3 components, new world | 2946.3 | 5009.6 | 3204.2 | 0.59 | 0.52 |
| Create 100k with 3 components, warm world | 1425.9 | 1872.1 | 1988.4 | 0.76 | 0.66 |
| Delete 100k with 3 components | 1556.1 | 2225.2 | 3561.5 | 0.70 | 0.51 |
| Add a component to 100k | 3045.1 | 3275.2 | 5276.0 | 0.93 | 1.10 |
| Remove a component from 100k | 3051.1 | 2685.2 | 5086.7 | 1.14 | 1.18 |

The first run had the warm create at 1.36, add at 1.23 and remove at 1.46. Two changes closed that: the step between two
archetypes keeps the list of columns to copy, and a typed `Spawn` or `Query` looks its archetypes up once per world. The
NativeAOT run also showed queries over two or more components allocating 48 bytes a call, in `Span.Sort`; they allocate
nothing now, and the template smoke checks it.

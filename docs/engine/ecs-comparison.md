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
  storage and query overhead, not the loop. The loops are methods of their own that are never inlined: inlined into a
  `foreach` with a `finally`, as ours has, the same loop compiles about 15% slower on an M5. Generated systems have no such
  `finally`.
- The libraries take turns inside each round and the order rotates, so heat and background load hit all of them.
- One thread. Jobs are measured by `JobBenchmarks` and `EcsBenchmarks` (`just bench`).
- "New world" includes growing the storage. "Warm world" creates entities where others were deleted, as a running game does.
- The last column is managed bytes allocated per run, for Mainframe, Friflo and Arch.

## Results

Cloud machine (4 shared vCPUs, x64, .NET 11.0.1, 30 rounds, 2026-12-23), medians in microseconds. The machine is noisy and
these do not decide anything; the M5's do.

| Case | Mainframe | Friflo 3.6.0 | Arch 3.2.0 | Mainframe / Friflo | The same, NativeAOT |
|---|---|---|---|---|---|
| Iterate 1 component, 100k | 50.2 | 48.5 | 51.1 | 1.04 | 1.02 |
| Iterate 2 components, 100k | 52.5 | 51.8 | 55.5 | 1.01 | 1.01 |
| Iterate 3 components, 100k | 48.8 | 55.8 | 58.0 | 0.88 | 1.02 |
| Iterate 2 components, 100k in 4 archetypes | 36.8 | 37.3 | 42.6 | 0.99 | 1.05 |
| Iterate 2 components, 1M | 499.2 | 453.3 | 609.8 | 1.10 | 0.99 |
| Read by handle, shuffled, 100k | 2173.6 | 2138.2 | 2944.0 | 1.02 | 0.93 |
| Create 100k with 1 component, new world | 2416.1 | 5106.4 | 2961.5 | 0.47 | 0.47 |
| Create 100k with 3 components, new world | 2696.7 | 5435.5 | 3412.9 | 0.50 | 0.52 |
| Create 100k with 3 components, warm world | 1699.7 | 2776.3 | 3062.5 | 0.61 | 0.57 |
| Delete 100k with 3 components | 1251.2 | 1444.1 | 3007.0 | 0.87 | 0.50 |
| Add a component to 100k | 3460.3 | 3216.9 | 5430.9 | 1.08 | 1.16 |
| Remove a component from 100k | 3409.1 | 2804.2 | 5297.1 | 1.22 | 1.17 |

The first run had the warm create at 1.36, add at 1.23 and remove at 1.46. Two changes closed that: the step between two
archetypes keeps the list of columns to copy, and a typed `Spawn` or `Query` looks its archetypes up once per world. The
NativeAOT run also showed queries over two or more components allocating 48 bytes a call, in `Span.Sort`; they allocate
nothing now, and the template smoke checks it.

The first M5 run (a busy machine) then had loops over 2 and 3 components at 1.17 to 1.30 for 100k entities and 1.38 to 1.70
for 1M. 16 KB chunks were too short; large archetypes now use 128 KB ones (ADR 0324). The table above is with that change.

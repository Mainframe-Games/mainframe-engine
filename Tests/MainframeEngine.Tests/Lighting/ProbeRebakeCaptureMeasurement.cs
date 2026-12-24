using System.Diagnostics;
using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Trees;

namespace MainframeEngine.Tests.Lighting;

/// <summary>
/// #485: what <see cref="LightProbeBakes.Invalidate(Entity, Aabb)"/> costs the main thread and what it retains, run by hand (explicit,
/// Release):
/// <c>dotnet test Tests/MainframeEngine.Tests -c Release --filter ProbeRebakeCaptureMeasurement --logger "console;verbosity=detailed" -- xUnit.Explicit=only</c>.
/// A 2 048 m terrain at 1 m, 4 000 static boxes and a 16 m volume; one small region is invalidated 20 times.
/// </summary>
public sealed class ProbeRebakeCaptureMeasurement(ITestOutputHelper output)
{
    private static long ThreadBytes() => GC.GetAllocatedBytesForCurrentThread(); // alloc-direct: a printed measurement, not a gate

    private static long TotalBytes() => GC.GetTotalAllocatedBytes(); // alloc-direct: a printed measurement, not a gate

    [Fact(Explicit = true)]
    public void MeasureRepeatedInvalidates()
    {
        using var world = new ProbeWorld();
        var data = TerrainData.Create(TerrainProfile.Realistic, 2048, 1f);
        world.Terrain(data, new Vector3(-1024f, 0f, -1024f));
        var box = new BoxMesh { Size = new Vector3(2f, 3f, 2f) };
        for (var i = 0; i < 4000; i++)
            world.Mesh(box, new Vector3(-900f + i % 64 * 28f, 1.5f, -900f + i / 64 * 28f));
        var volume = world.Volume(new Vector3(0f, 2.5f, 0f), new Vector3(16f, 4f, 16f), new LightProbeBakeSettings { ProbeSpacing = new Vector3(2f), RaysPerProbe = 64, Bounces = 1 });
        world.Bake(volume);

        var process = Process.GetCurrentProcess();
        var watch = new Stopwatch();

        // The capture's parts on their own (main thread), and what building their scene allocates (the task).
        (string Name, Action<ProbeWorld> Fill)[] parts =
        [
            ("terrain", w => w.Terrain(data, new Vector3(-1024f, 0f, -1024f))),
            ("4000 instances of one mesh", w =>
            {
                for (var i = 0; i < 4000; i++)
                    w.Mesh(box, new Vector3(i, 0f, 0f));
            }),
            ("4000 meshes", w =>
            {
                for (var i = 0; i < 4000; i++)
                    w.Mesh(new BoxMesh { Size = new Vector3(2f, 3f, 2f) }, new Vector3(i, 0f, 0f));
            }),
        ];
        foreach (var (name, fill) in parts)
        {
            using var part = new ProbeWorld();
            fill(part);
            var best = double.MaxValue;
            long captured = 0, built = 0;
            for (var i = 0; i < 5; i++)
            {
                var before = ThreadBytes();
                watch.Restart();
                var inputs = part.Capture();
                best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
                captured = ThreadBytes() - before;
                before = ThreadBytes();
                inputs.Replay().Build();
                built = ThreadBytes() - before;
            }

            output.WriteLine($"{name}: capture {best:F2} ms, {captured / 1048576.0:F1} MB; build {built / 1048576.0:F1} MB");
        }

        for (var call = 0; call < 20; call++)
        {
            var allocated = TotalBytes();
            world.Bakes.Invalidate(volume, new Aabb(new Vector3(-1f, 0f, -1f), new Vector3(1f, 4f, 1f)));
            double first = 0, worst = 0;
            for (var i = 0; i < 100_000 && world.Bakes.IsRebaking(volume); i++)
            {
                watch.Restart();
                world.Tick();
                var ms = watch.Elapsed.TotalMilliseconds;
                if (i == 0)
                    first = ms; // the tick that captures
                else
                    worst = Math.Max(worst, ms);
                Thread.Sleep(1);
            }

            process.Refresh();
            output.WriteLine($"call {call}: capture tick {first:F1} ms, worst other tick {worst:F1} ms, allocated {(TotalBytes() - allocated) / 1048576.0:F0} MB, managed {GC.GetTotalMemory(false) / 1048576.0:F0} MB, " +
                             $"resident {process.WorkingSet64 / 1048576.0:F0} MB, gen2 collections {GC.CollectionCount(2)}");
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        process.Refresh();
        output.WriteLine($"after a full collection: managed {GC.GetTotalMemory(true) / 1048576.0:F0} MB, resident {process.WorkingSet64 / 1048576.0:F0} MB");
    }

    /// <summary>
    /// A scene like a builder game's island (game issue solarpunk-colonysim#38): a 2 048 m terrain at 1 m, a forest
    /// of 30 000 trees (three species, seven variants), 200 trees on their own, 16 multimeshes of 2 500 instances,
    /// 3 000 building chunks with a mesh each and 1 000 props sharing one. Each part gives an entity to move.
    /// </summary>
    private static readonly (string Name, Func<ProbeWorld, Entity> Fill)[] Island =
    [
        ("terrain 2048 m", static w => w.Terrain(TerrainData.Create(TerrainProfile.Realistic, 2048, 1f), new Vector3(-1024f, 0f, -1024f))),
        ("forest of 30000", static w =>
        {
            const int count = 30_000;
            TreeSpecies[] species =
            [
                new() { Preset = "Aspen Small", Seeds = [1, 2, 3] },
                new() { Preset = "Bush 2", Style = TreeStyle.LowPoly, Seeds = [4, 5, 6] },
                new() { Preset = "Oak Medium", Seeds = [7] },
            ];
            var placements = new TreePlacement[count];
            var side = (int)MathF.Ceiling(MathF.Sqrt(count));
            for (var i = 0; i < count; i++)
                placements[i] = new TreePlacement(new Vector3(-1000f + i % side * (2000f / side), 0f, -1000f + i / side * (2000f / side)), i * 0.7f, 0.8f + 0.1f * (i % 3), i % 3);
            return w.World.Spawn(LocalTransform.Identity, new Forest(ResourceHandle.Of(new TreePlacements(species, placements))));
        }),
        ("200 trees", static w =>
        {
            var species = Enumerable.Range(1, 4).Select(seed => ResourceHandle.Of(new TreeSpecies { Preset = "Aspen Small", Seeds = [seed] })).ToArray();
            return Last(200, i => w.World.Spawn(new LocalTransform(new Vector3(-500f + i % 20 * 50f, 0f, -500f + i / 20 * 50f)), new TreeInstance(species[i % 4])));
        }),
        ("16 multimeshes x 2500", static w =>
        {
            var crop = new BoxMesh { Size = new Vector3(0.5f, 1f, 0.5f) };
            return Last(16, m =>
            {
                var transforms = new Transform3D[2_500];
                for (var i = 0; i < transforms.Length; i++)
                    transforms[i] = Transform3D.FromTrs(new Vector3(i % 50 * 2f, 0.5f, i / 50 * 2f), Quaternion.Identity, Vector3.One);
                return w.World.Spawn(new LocalTransform(new Vector3(-800f + m % 4 * 400f, 0f, -800f + m / 4 * 400f)),
                    new MultiMeshInstance(ResourceHandle.Of(new MultiMesh { Mesh = crop, Transforms = transforms })));
            });
        }),
        ("3000 chunk meshes", static w => Last(3000, i => w.Mesh(new BoxMesh { Size = new Vector3(8f, 6f + i % 5, 8f) }, ChunkAt(i)))),
        ("1000 props, one mesh", static w =>
        {
            var prop = new BoxMesh { Size = new Vector3(1f, 2f, 1f) };
            return Last(1000, i => w.Mesh(prop, new Vector3(-890f + i % 40 * 45f, 1f, -890f + i / 40 * 45f)));
        }),
    ];

    private static Entity Last(int count, Func<int, Entity> spawn)
    {
        Entity last = default;
        for (var i = 0; i < count; i++)
            last = spawn(i);
        return last;
    }

    private static Vector3 ChunkAt(int i) => new(-900f + i % 60 * 30f, 3f, -900f + i / 60 * 30f);

    private static Entity FindMesh(World world, Vector3 at)
    {
        foreach (var chunk in world.Query<MeshInstance, LocalTransform>())
        {
            var places = chunk.ReadColumn<LocalTransform>();
            for (var i = 0; i < places.Length; i++)
            {
                if (places[i].Translation == at)
                    return chunk.Entities[i];
            }
        }

        throw new InvalidOperationException($"No mesh stands at {at}.");
    }

    private static Entity WholeIsland(ProbeWorld world)
    {
        Entity last = default;
        foreach (var (_, fill) in Island)
            last = fill(world);
        return last;
    }

    [Fact(Explicit = true)]
    public void MeasureAnIslandPerCategory()
    {
        var watch = new Stopwatch();
        foreach (var (name, fill) in Island.Append(("whole island", WholeIsland)))
        {
            using var world = new ProbeWorld();
            var moved = fill(world);
            double capture = double.MaxValue, build = double.MaxValue;
            long captured = 0, built = 0;
            for (var i = 0; i < 4; i++)
            {
                var before = ThreadBytes();
                watch.Restart();
                var inputs = world.Capture();
                capture = Math.Min(capture, watch.Elapsed.TotalMilliseconds);
                captured = ThreadBytes() - before;
                before = TotalBytes();
                watch.Restart();
                var replayed = inputs.Replay();
                var rms = watch.Elapsed.TotalMilliseconds;
                var rb = TotalBytes() - before;
                var scene = replayed.Build();
                build = Math.Min(build, watch.Elapsed.TotalMilliseconds);
                built = TotalBytes() - before;
                if (i == 3)
                    output.WriteLine($"   replay {rms:F1} ms {rb / 1048576.0:F1} MB; {scene.Describe()}");
            }

            output.WriteLine($"{name}: capture {capture:F2} ms, {captured / 1048576.0:F2} MB; build {build:F1} ms, {built / 1048576.0:F1} MB");

            // The re-bake's path: what a cache keeps. The first capture and build fill it; the next ones change nothing;
            // the last one follows one moved entity.
            var cache = new ProbeBakeSceneBuilder.SceneCache();
            for (var i = 0; i < 5; i++)
            {
                if (i == 4)
                    world.World.Get<LocalTransform>(moved).Translation.Z += 1f;
                var before = ThreadBytes();
                watch.Restart();
                var inputs = world.Capture(cache: cache);
                capture = watch.Elapsed.TotalMilliseconds;
                captured = ThreadBytes() - before;
                before = TotalBytes();
                watch.Restart();
                inputs.Build();
                build = watch.Elapsed.TotalMilliseconds;
                built = TotalBytes() - before;
                if (i is 0 or 3 or 4)
                    output.WriteLine($"   kept, {(i == 0 ? "first" : i == 3 ? "unchanged" : "one moved")}: capture {capture:F2} ms, {captured / 1024.0:F0} KB, " +
                                     $"{cache.InputsRead} entities read; build {build:F1} ms, {built / 1048576.0:F2} MB");
            }
        }

    }

    /// <summary>
    /// The island with a volume like the game's (terrain-following, 16 m, three layers, a ground function; relit or not):
    /// a building chunk gets a new mesh and its bounds are invalidated, 12 times.
    /// </summary>
    [Theory(Explicit = true)]
    [InlineData(false)]
    [InlineData(true)]
    public void MeasureIslandInvalidates(bool relight)
    {
        using var world = new ProbeWorld();
        WholeIsland(world);
        if (relight)
            world.Day(10f, 40f, 172);
        else
            world.World.Spawn(new LocalTransform(Vector3.Zero, Quaternion.CreateFromYawPitchRoll(0.5f, -0.9f, 0f)), new DirectionalLightSource());
        var volume = world.Volume(Vector3.Zero, new Vector3(2048f, 100f, 2048f), new LightProbeBakeSettings
        {
            Layout = ProbeLayout.TerrainFollowing,
            ProbeSpacing = new Vector3(16f, 0f, 16f),
            LayerHeights = [2f, 8f, 24f],
            GroundHeight = static (x, z) => 0.001f * (x + z),
            RaysPerProbe = 64,
            Bounces = 1,
            Relight = relight,
        });
        world.Tick();
        var watch = Stopwatch.StartNew();
        var data = world.Bake(volume);
        output.WriteLine($"baked {data.Grid.ProbeCount} probes in {watch.Elapsed.TotalSeconds:F1} s");
        double idle = 0;
        for (var i = 0; i < 60; i++)
        {
            watch.Restart();
            world.Tick();
            if (i >= 30) // the first ticks relight the fresh bake
                idle = Math.Max(idle, watch.Elapsed.TotalMilliseconds);
        }

        output.WriteLine($"worst of 30 ticks without a re-bake: {idle:F2} ms");
        var process = Process.GetCurrentProcess();
        GC.Collect();
        var gen2 = GC.CollectionCount(2);
        for (var call = 0; call < 12; call++)
        {
            var at = ChunkAt(1000 + call * 7);
            var chunk = FindMesh(world.World, at);
            world.World.Get<MeshInstance>(chunk).Mesh = ResourceHandle.Of<Mesh>(new BoxMesh { Size = new Vector3(8f, 10f + call, 8f) });
            var allocated = TotalBytes();
            world.Bakes.Invalidate(volume, new Aabb(at - new Vector3(4f, 3f, 4f), at + new Vector3(4f, 12f, 4f)));
            double first = 0, worst = 0;
            long firstBytes = 0;
            var ticks = 0;
            for (; ticks < 100_000 && world.Bakes.IsRebaking(volume); ticks++)
            {
                var before = ThreadBytes();
                watch.Restart();
                world.Tick();
                var ms = watch.Elapsed.TotalMilliseconds;
                if (ticks == 0)
                    (first, firstBytes) = (ms, ThreadBytes() - before); // the tick that captures
                else
                    worst = Math.Max(worst, ms);
                Thread.Sleep(1);
            }

            output.WriteLine($"call {call}: capture tick {first:F2} ms ({firstBytes / 1024.0:F0} KB on the main thread), worst other tick {worst:F1} ms, {ticks} ticks, " +
                             $"allocated {(TotalBytes() - allocated) / 1048576.0:F0} MB, managed {GC.GetTotalMemory(false) / 1048576.0:F0} MB, gen2 collections {GC.CollectionCount(2) - gen2}");
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        process.Refresh();
        output.WriteLine($"after a full collection: managed {GC.GetTotalMemory(true) / 1048576.0:F0} MB, resident {process.WorkingSet64 / 1048576.0:F0} MB");
    }
}

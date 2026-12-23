using System.Diagnostics;
using System.Numerics;
using MainframeEngine.Trees;

namespace MainframeEngine.Tests.Lighting;

/// <summary>
/// #485: what <see cref="LightProbeVolume.Invalidate"/> costs the main thread and what it retains, run by hand (explicit,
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
        var tree = new SceneTree { EditMode = true };
        var root = new Node3D { Name = "Scene" };
        var terrain = new Terrain3D { Name = "Terrain", Data = TerrainData.Create(TerrainProfile.Realistic, 2048, 1f), Position = new Vector3(-1024f, 0f, -1024f) };
        root.AddChild(terrain);
        var box = new BoxMesh { Size = new Vector3(2f, 3f, 2f) };
        for (var i = 0; i < 4000; i++)
            root.AddChild(new MeshInstance3D { Mesh = box, Position = new Vector3(-900f + i % 64 * 28f, 1.5f, -900f + i / 64 * 28f) });
        var volume = new LightProbeVolume
        {
            Position = new Vector3(0f, 2.5f, 0f),
            Size = new Vector3(16f, 4f, 16f),
            ProbeSpacing = new Vector3(2f),
            RaysPerProbe = 64,
            Bounces = 1,
        };
        root.AddChild(volume);
        tree.Root.AddChild(root);
        volume.Bake(cancellation: TestContext.Current.CancellationToken);

        var process = Process.GetCurrentProcess();
        var watch = new Stopwatch();

        // The capture's parts on their own (main thread), and what building their scene allocates (the task).
        var meshes = new Node3D { Name = "Shared" };
        var unique = new Node3D { Name = "Unique" };
        for (var i = 0; i < 4000; i++)
        {
            meshes.AddChild(new MeshInstance3D { Mesh = box, Position = new Vector3(i, 0f, 0f) });
            unique.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(2f, 3f, 2f) }, Position = new Vector3(i, 0f, 0f) });
        }

        tree.Root.AddChild(meshes);
        tree.Root.AddChild(unique);
        foreach (var (name, node) in new (string, Node)[] { ("terrain", terrain), ("4000 instances of one mesh", meshes), ("4000 meshes", unique) })
        {
            double best = double.MaxValue;
            long captured = 0, built = 0;
            for (var i = 0; i < 5; i++)
            {
                var before = ThreadBytes();
                watch.Restart();
                var inputs = ProbeBakeSceneBuilder.Capture(node);
                best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
                captured = ThreadBytes() - before;
                before = ThreadBytes();
                inputs.Replay().Build();
                built = ThreadBytes() - before;
            }

            output.WriteLine($"{name}: capture {best:F2} ms, {captured / 1048576.0:F1} MB; build {built / 1048576.0:F1} MB");
        }

        tree.Root.RemoveChild(meshes);
        tree.Root.RemoveChild(unique);
        for (var call = 0; call < 20; call++)
        {
            var allocated = TotalBytes();
            volume.Invalidate(new Aabb(new Vector3(-1f, 0f, -1f), new Vector3(1f, 4f, 1f)));
            double first = 0, worst = 0;
            for (var i = 0; i < 100_000 && volume.IsRebaking; i++)
            {
                watch.Restart();
                tree.Tick(new GameTime { DeltaTime = 1f / 60f });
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
        tree.Shutdown();
    }

    /// <summary>
    /// A scene like a builder game's island (game issue solarpunk-colonysim#38): a 2 048 m terrain at 1 m, a tree scatter
    /// of 30 000 placements (three species, seven variants), 200 <see cref="Tree3D"/>s, 16 multimeshes of 2 500 instances,
    /// 3 000 building chunks with a mesh each and 1 000 props sharing one.
    /// </summary>
    internal static (SceneTree Tree, Node3D Root, (string Name, Node Node)[] Categories) Island(int scatter = 30_000, int multimesh = 2_500)
    {
        var tree = new SceneTree { EditMode = true };
        var root = new Node3D { Name = "Scene" };
        var terrain = new Terrain3D { Name = "Terrain", Data = TerrainData.Create(TerrainProfile.Realistic, 2048, 1f), Position = new Vector3(-1024f, 0f, -1024f) };
        root.AddChild(terrain);

        var forest = new TreeScatter
        {
            Name = "Forest",
            Species =
            [
                new TreeSpecies { Preset = "Aspen Small", Seeds = [1, 2, 3] },
                new TreeSpecies { Preset = "Bush 2", Style = TreeStyle.LowPoly, Seeds = [4, 5, 6] },
                new TreeSpecies { Preset = "Oak Medium", Seeds = [7] },
            ],
        };
        var placements = new TreePlacement[scatter];
        var side = (int)MathF.Ceiling(MathF.Sqrt(scatter));
        for (var i = 0; i < scatter; i++)
            placements[i] = new TreePlacement(new Vector3(-1000f + i % side * (2000f / side), 0f, -1000f + i / side * (2000f / side)), i * 0.7f, 0.8f + 0.1f * (i % 3), i % 3);
        forest.SetPlacements(placements);
        root.AddChild(forest);

        var trees = new Node3D { Name = "Trees" };
        for (var i = 0; i < 200; i++)
            trees.AddChild(new Tree3D { Preset = "Aspen Small", Seed = 1 + i % 4, Position = new Vector3(-500f + i % 20 * 50f, 0f, -500f + i / 20 * 50f) });
        root.AddChild(trees);

        var crops = new Node3D { Name = "Multimeshes" };
        var crop = new BoxMesh { Size = new Vector3(0.5f, 1f, 0.5f) };
        for (var m = 0; m < 16; m++)
        {
            var transforms = new Transform3D[multimesh];
            for (var i = 0; i < multimesh; i++)
                transforms[i] = Transform3D.FromTrs(new Vector3(i % 50 * 2f, 0.5f, i / 50 * 2f), Quaternion.Identity, Vector3.One);
            crops.AddChild(new MultiMeshInstance3D { Multimesh = new MultiMesh { Mesh = crop, Transforms = transforms }, Position = new Vector3(-800f + m % 4 * 400f, 0f, -800f + m / 4 * 400f) });
        }

        root.AddChild(crops);

        var chunks = new Node3D { Name = "Chunks" };
        for (var i = 0; i < 3000; i++)
            chunks.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(8f, 6f + i % 5, 8f) }, Position = new Vector3(-900f + i % 60 * 30f, 3f, -900f + i / 60 * 30f) });
        root.AddChild(chunks);

        var props = new Node3D { Name = "Props" };
        var prop = new BoxMesh { Size = new Vector3(1f, 2f, 1f) };
        for (var i = 0; i < 1000; i++)
            props.AddChild(new MeshInstance3D { Mesh = prop, Position = new Vector3(-890f + i % 40 * 45f, 1f, -890f + i / 40 * 45f) });
        root.AddChild(props);
        tree.Root.AddChild(root);
        return (tree, root, [("terrain 2048 m", terrain), ($"scatter {scatter}", forest), ("200 Tree3D", trees), ($"16 multimeshes x {multimesh}", crops),
            ("3000 chunk meshes", chunks), ("1000 props, one mesh", props), ("whole scene", root)]);
    }

    [Fact(Explicit = true)]
    public void MeasureAnIslandPerCategory()
    {
        var (tree, _, categories) = Island();
        var watch = new Stopwatch();
        foreach (var (name, node) in categories)
        {
            double capture = double.MaxValue, build = double.MaxValue;
            long captured = 0, built = 0;
            for (var i = 0; i < 4; i++)
            {
                var before = ThreadBytes();
                watch.Restart();
                var inputs = ProbeBakeSceneBuilder.Capture(node);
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
            // the last one follows one moved node (the category's first child, or the node itself).
            var cache = new ProbeBakeSceneBuilder.SceneCache();
            var moved = node.Children.Count > 0 && node is not TreeScatter ? (Node3D)node.Children[0] : (Node3D)node;
            for (var i = 0; i < 5; i++)
            {
                if (i == 4)
                    moved.Position += new Vector3(0f, 0f, 1f);
                var before = ThreadBytes();
                watch.Restart();
                var inputs = ProbeBakeSceneBuilder.Capture(node, cache: cache);
                capture = watch.Elapsed.TotalMilliseconds;
                captured = ThreadBytes() - before;
                before = TotalBytes();
                watch.Restart();
                inputs.Build();
                build = watch.Elapsed.TotalMilliseconds;
                built = TotalBytes() - before;
                if (i is 0 or 3 or 4)
                    output.WriteLine($"   kept, {(i == 0 ? "first" : i == 3 ? "unchanged" : "one node moved")}: capture {capture:F2} ms, {captured / 1024.0:F0} KB, " +
                                     $"{cache.NodesRead} nodes read; build {build:F1} ms, {built / 1048576.0:F2} MB");
            }
        }

        tree.Shutdown();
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
        var (tree, root, categories) = Island();
        root.AddChild(new DirectionalLight3D { Name = "Sun", RotationDegrees = new Vector3(-50f, 30f, 0f) });
        if (relight)
            root.AddChild(new DayNightCycle { Name = "Cycle", TimeOfDay = 10f, DayLengthSeconds = 0f });
        var volume = new LightProbeVolume
        {
            Layout = ProbeLayout.TerrainFollowing,
            Size = new Vector3(2048f, 100f, 2048f),
            ProbeSpacing = new Vector3(16f, 0f, 16f),
            LayerHeights = [2f, 8f, 24f],
            GroundHeight = static (x, z) => 0.001f * (x + z),
            RaysPerProbe = 64,
            Bounces = 1,
            Relight = relight,
        };
        root.AddChild(volume);
        var watch = Stopwatch.StartNew();
        volume.Bake(cancellation: TestContext.Current.CancellationToken);
        output.WriteLine($"baked {volume.Data!.Grid.ProbeCount} probes in {watch.Elapsed.TotalSeconds:F1} s");
        var chunks = categories.First(c => c.Name.Contains("chunk")).Node;
        double idle = 0;
        for (var i = 0; i < 60; i++)
        {
            watch.Restart();
            tree.Tick(new GameTime { DeltaTime = 1f / 60f });
            if (i >= 30) // the first ticks relight the fresh bake
                idle = Math.Max(idle, watch.Elapsed.TotalMilliseconds);
        }

        output.WriteLine($"worst of 30 ticks without a re-bake: {idle:F2} ms");
        var process = Process.GetCurrentProcess();
        GC.Collect();
        var gen2 = GC.CollectionCount(2);
        for (var call = 0; call < 12; call++)
        {
            var chunk = (MeshInstance3D)chunks.Children[1000 + call * 7];
            chunk.Mesh = new BoxMesh { Size = new Vector3(8f, 10f + call, 8f) };
            var allocated = TotalBytes();
            volume.Invalidate(new Aabb(chunk.GlobalPosition - new Vector3(4f, 3f, 4f), chunk.GlobalPosition + new Vector3(4f, 12f, 4f)));
            double first = 0, worst = 0;
            long firstBytes = 0;
            var ticks = 0;
            for (; ticks < 100_000 && volume.IsRebaking; ticks++)
            {
                var before = ThreadBytes();
                watch.Restart();
                tree.Tick(new GameTime { DeltaTime = 1f / 60f });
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
        tree.Shutdown();
    }
}

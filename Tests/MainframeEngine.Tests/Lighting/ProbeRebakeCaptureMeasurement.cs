using System.Diagnostics;
using System.Numerics;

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
}

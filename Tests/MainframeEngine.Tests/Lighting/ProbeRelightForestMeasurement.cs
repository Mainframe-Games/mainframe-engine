using System.Diagnostics;
using System.Numerics;
using MainframeEngine.Trees;

namespace MainframeEngine.Tests.Lighting;

/// <summary>
/// #261 (ADR 0300): the relight's cost at the Forest's scale, run by hand (explicit; minutes on every core, Release):
/// <c>dotnet test Tests/MainframeEngine.Tests -c Release --filter ProbeRelightForestMeasurement --logger "console;verbosity=detailed" -- xUnit.Explicit=only</c>.
/// The Forest's volume (320 m, 2.5 m columns, its 8 layers: 129 × 8 × 129 = 133 128 probes, 192 rays, 2 bounces) over a
/// rolling 320 m terrain with ≈ 2 400 trees and 180 bushes of the engine's presets. Prints the bake time without and with
/// the relight data, the data's bytes, a slice's worker time at the default budget and a sweep on the job workers.
/// </summary>
public sealed class ProbeRelightForestMeasurement(ITestOutputHelper output)
{
    private static readonly ProbeSunPath Path = new(47f, 172, 0f);

    [Fact(Explicit = true)]
    public void MeasureTheRelightAtTheForestsScale()
    {
        var cancel = TestContext.Current.CancellationToken;
        var builder = ForestShapedScene();
        var grid = new ProbeGrid(ProbeLayout.TerrainFollowing, Vector3.Zero, new Vector3(2.5f), 129, 8, 129,
            [0.3f, 1.2f, 2.5f, 4.5f, 7.5f, 12f, 18f, 27f]);
        var settings = new ProbeBakeSettings { RaysPerProbe = 192, Bounces = 2 };

        var environment = new WorldEnvironment { Sky = new Sky { Mode = SkyEnvironmentType.Physical }, AmbientEnergy = 1f };
        var noon = Path.SunDirection(12f);
        var radiance = 3f * environment.Sky.PhysicalSettings.SunTransmittance(noon);
        builder.SunDirection = noon;
        builder.SunRadiance = radiance;
        builder.Sky = ProbeBakeSceneBuilder.SkyFrom(environment.Settings, noon, radiance);

        var watch = Stopwatch.StartNew();
        ProbeBaker.Bake(builder.Build(), grid, settings, null, cancel);
        var staticBake = watch.Elapsed.TotalSeconds;
        watch.Restart();
        var data = ProbeBaker.Bake(builder.Build(excludeLighting: true), grid, settings with { SunPath = Path }, null, cancel).Data;
        var relightBake = watch.Elapsed.TotalSeconds;
        var relight = data.Relight!;
        var probes = grid.CountX * grid.CountY * grid.CountZ;
        output.WriteLine($"{probes} probes on {Environment.ProcessorCount} cores: static bake {staticBake:F1} s, relightable bake {relightBake:F1} s.");
        output.WriteLine($"Relight data {relight.Bytes / 1048576.0:F1} MB ({relight.Bytes / (double)probes:F0} B/probe, {relight.Hits.Length / (double)probes:F1} hits/probe)," +
                         $" + working set {probes * 2 * LightProbeData.CoefficientsPerProbe * 4 / 1048576.0:F1} MB.");

        // A slice's worker time (one thread), the default budget's work per frame.
        var single = new ProbeRelighter(relight, data);
        Span<Vector3> sky = stackalloc Vector3[9];
        var evening = Path.SunDirection(17f);
        var eveningRadiance = 3f * environment.Sky.PhysicalSettings.SunTransmittance(evening);
        ProbeBakeSceneBuilder.SkyInto(environment.Settings, 1f, evening, eveningRadiance, sky);
        single.SetLighting(17f, evening, eveningRadiance, sky);
        single.RelightSlices(0, 4); // warm up
        watch.Restart();
        single.RelightSlices(0, grid.CountZ);
        var perSlice = watch.Elapsed.TotalMilliseconds / grid.CountZ;
        output.WriteLine($"One slice ({grid.CountX * grid.CountY} probes) on one thread: {perSlice:F2} ms ({perSlice * 1e6 / (grid.CountX * grid.CountY) / 1000:F1} µs/probe).");

        // A sweep on the job workers, a frame at a time: the jobs' wall time and the main thread's (publish, sky).
        var workers = Math.Max(1, Environment.ProcessorCount - 1);
        using var jobs = new JobScheduler(workers, "Relight measurement");
        var relighter = new ProbeRelighter(relight, data, jobs);
        relighter.Step(17f, evening, eveningRadiance, environment.Settings, 1f);
        var frames = 0;
        double mainMs = 0, mainWorst = 0, jobMs = 0, jobWorst = 0;
        var frame = new Stopwatch();
        while (relighter.SweepsCompleted < 2 && frames < 2000)
        {
            frame.Restart();
            relighter.Frame();
            var main = frame.Elapsed.TotalMilliseconds;
            frame.Restart();
            relighter.Complete();
            var job = frame.Elapsed.TotalMilliseconds;
            mainMs += main;
            jobMs += job;
            if (frames >= 2) // the first two frames take the step's sky and warm up
            {
                mainWorst = Math.Max(mainWorst, main);
                jobWorst = Math.Max(jobWorst, job);
            }
            else
            {
                output.WriteLine($"Frame {frames}: main thread {main:F3} ms, jobs {job:F3} ms.");
            }

            frames++;
        }

        output.WriteLine($"{workers} workers: {frames} frames for 2 sweeps; main thread {mainMs / frames:F3} ms/frame (worst after frame 2: {mainWorst:F3})," +
                         $" the frame's jobs {jobMs / frames:F3} ms wall (worst {jobWorst:F3}); a sweep is {frames / 2} frames ≈ {frames / 2 / 60.0:F1} s at 60 fps.");
    }

    // A rolling 320 m terrain and the Forest's tree count in a jittered 4 m-cell scatter (≈ 37 % of cells), bushes between.
    private static ProbeBakeSceneBuilder ForestShapedScene()
    {
        var data = new TerrainData { SizeMeters = 320, VertexSpacing = 1f, ChunkMeters = 32, HeightMin = -16f, HeightMax = 48f };
        var terrain = new Terrain3D { Data = data };
        data.EnsureLoaded();
        float Height(float x, float z) => 8f + 6f * MathF.Sin(x * 0.02f) * MathF.Cos(z * 0.017f) + 1.5f * MathF.Sin(x * 0.11f + z * 0.07f);
        terrain.SetHeightsFrom(Height);
        var builder = new ProbeBakeSceneBuilder();
        builder.AddTerrain(terrain);

        string[] species = ["Pine Large", "Pine Medium", "Spruce Medium", "Aspen Large", "Ash Medium", "Beech Medium"];
        var trees = Array.ConvertAll(species, s => TreeMesh.Generate(TreePresets.Load(s), 7, TreeStyle.Realistic));
        var bush = TreeMesh.Generate(TreePresets.Load("Bush 1"), 3, TreeStyle.Realistic);
        var leaves = new FoliageMaterial3D();
        var rng = new Random(261);
        int placedTrees = 0, placedBushes = 0;
        for (var cz = 0; cz < 80; cz++)
            for (var cx = 0; cx < 80; cx++)
            {
                var roll = rng.NextDouble();
                var x = cx * 4f + 0.5f + (float)rng.NextDouble() * 3f;
                var z = cz * 4f + 0.5f + (float)rng.NextDouble() * 3f;
                var at = Transform3D.FromTrs(new Vector3(x, Height(x, z), z), Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)rng.NextDouble() * MathF.Tau), Vector3.One);
                if (roll < 0.375 && placedTrees < 2400)
                {
                    builder.AddTreeInstance(trees[rng.Next(trees.Length)], null, leaves, at);
                    placedTrees++;
                }
                else if (roll < 0.405 && placedBushes < 180)
                {
                    builder.AddTreeInstance(bush, null, leaves, at);
                    placedBushes++;
                }
            }

        return builder;
    }
}

using System.Numerics;

namespace MainframeEngine.Tests.Lighting;

/// <summary>
/// #261 (ADR 0300): probe bounce that follows the day/night cycle. The relightable bake (hits, the sun's visibility along
/// the path, the hash without the time of day) and the relight sweep against fresh bakes on an analytic scene: a sunlit
/// floor (albedo 0.5), a white wall along x whose face looks south and a red wall along z whose face looks west (the
/// evening sun lights it), a 9 × 3 × 9 box volume at 2 m, a physical sky, a sun path at latitude 40 on day 172.
/// </summary>
public class ProbeRelightTests
{
    private const int Per = LightProbeData.CoefficientsPerProbe;
    private const float Latitude = 40f;
    private const int Day = 172;
    private const float Illuminance = 3f;

    private static readonly ProbeSunPath Path = new(Latitude, Day, 0f);
    private static readonly ProbeGrid Grid = new(ProbeLayout.Box, new Vector3(-8f, 0.5f, -8f), new Vector3(2f), 9, 3, 9, []);
    private static readonly Vector3 Red = new(0.8f, 0.08f, 0.06f);

    // ── The scene ────────────────────────────────────────────────────────────────────────────────────────────────

    private static WorldEnvironment Environment() => new()
    {
        Sky = new Sky { Mode = SkyEnvironmentType.Physical },
        AmbientSource = AmbientSource.Sky,
        AmbientEnergy = 1f,
    };

    // What a DayNightCycle gives the bake at `hours`: the direction, and the sun through the atmosphere.
    private static (Vector3 Direction, Vector3 Radiance) Sun(WorldEnvironment environment, float hours)
    {
        var direction = Path.SunDirection(hours);
        return (direction, Illuminance * environment.Sky!.PhysicalSettings.SunTransmittance(direction));
    }

    private static void AddQuad(ProbeBakeSceneBuilder builder, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 facing, Vector3 albedo)
    {
        if (Vector3.Dot(Vector3.Cross(b - a, c - a), facing) < 0f)
            (b, d) = (d, b);
        builder.AddTriangles([a, b, c, d], [0, 1, 2, 0, 2, 3], albedo);
    }

    private static void AddBlock(ProbeBakeSceneBuilder builder, Vector3 centre, Vector3 half, Vector3 albedo)
    {
        Vector3 P(int x, int y, int z) => centre + new Vector3(x * half.X, y * half.Y, z * half.Z);
        AddQuad(builder, P(-1, -1, -1), P(1, -1, -1), P(1, -1, 1), P(-1, -1, 1), -Vector3.UnitY, albedo);
        AddQuad(builder, P(-1, 1, -1), P(1, 1, -1), P(1, 1, 1), P(-1, 1, 1), Vector3.UnitY, albedo);
        AddQuad(builder, P(-1, -1, -1), P(-1, 1, -1), P(-1, 1, 1), P(-1, -1, 1), -Vector3.UnitX, albedo);
        AddQuad(builder, P(1, -1, -1), P(1, 1, -1), P(1, 1, 1), P(1, -1, 1), Vector3.UnitX, albedo);
        AddQuad(builder, P(-1, -1, -1), P(1, -1, -1), P(1, 1, -1), P(-1, 1, -1), -Vector3.UnitZ, albedo);
        AddQuad(builder, P(-1, -1, 1), P(1, -1, 1), P(1, 1, 1), P(-1, 1, 1), Vector3.UnitZ, albedo);
    }

    // The floor (64 × 64 m), the white wall along x at z = −6 (6 m high), the red wall along z at x = 6.
    private static ProbeBakeSceneBuilder Scene(WorldEnvironment environment, float hours)
    {
        var (direction, radiance) = Sun(environment, hours);
        var builder = new ProbeBakeSceneBuilder
        {
            SunDirection = direction,
            SunRadiance = radiance,
            Sky = ProbeBakeSceneBuilder.SkyFrom(environment, direction, radiance),
        };
        AddQuad(builder, new(-32, 0, -32), new(-32, 0, 32), new(32, 0, 32), new(32, 0, -32), Vector3.UnitY, new Vector3(0.5f));
        AddBlock(builder, new Vector3(0f, 3f, -6f), new Vector3(10f, 3f, 0.2f), new Vector3(0.9f));
        AddBlock(builder, new Vector3(6f, 3f, 0f), new Vector3(0.2f, 3f, 10f), Red);
        return builder;
    }

    private static ProbeBakeSettings Settings(bool relight) => new()
    {
        RaysPerProbe = 256,
        BounceRays = 128,
        Bounces = 3,
        SunPath = relight ? Path : null,
        RelightRays = 32,
    };

    private static LightProbeData Bake(WorldEnvironment environment, float hours, bool relight) =>
        ProbeBaker.Bake(Scene(environment, hours).Build(excludeLighting: relight), Grid, Settings(relight), null,
            TestContext.Current.CancellationToken).Data;

    private static readonly Vector3[] Directions = [Vector3.UnitY, -Vector3.UnitY, -Vector3.UnitZ, Vector3.UnitX];

    // The bounce's ambient colour facing `n` at probe `p`.
    private static Vector3 Bounce(ReadOnlySpan<float> c, int p, Vector3 n)
    {
        var o = p * Per;
        return new Vector3(
            SphericalHarmonics.L1Irradiance(c[o + 4], new Vector3(c[o + 5], c[o + 6], c[o + 7]), n),
            SphericalHarmonics.L1Irradiance(c[o + 8], new Vector3(c[o + 9], c[o + 10], c[o + 11]), n),
            SphericalHarmonics.L1Irradiance(c[o + 12], new Vector3(c[o + 13], c[o + 14], c[o + 15]), n));
    }

    private static float Luminance(Vector3 c) => 0.2126f * c.X + 0.7152f * c.Y + 0.0722f * c.Z;

    private static float MeanBounce(LightProbeData data, bool[] valid)
    {
        var sum = 0f;
        var count = 0;
        for (var p = 0; p < valid.Length; p++)
        {
            if (!valid[p])
                continue;
            foreach (var n in Directions)
                sum += Luminance(Bounce(data.Coefficients, p, n));
            count += Directions.Length;
        }

        return sum / count;
    }

    // The red share (r / (r + g + b)) of the bounce towards the red wall, over the valid probes.
    private static float RedShare(LightProbeData data, bool[] valid)
    {
        var sum = Vector3.Zero;
        for (var p = 0; p < valid.Length; p++)
            if (valid[p])
                sum += Bounce(data.Coefficients, p, Vector3.UnitX);
        return sum.X / (sum.X + sum.Y + sum.Z);
    }

    // ── Phase 2: the relightable bake ────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void WithoutRelightTheBakeIsUnchanged()
    {
        var environment = Environment();
        var builder = Scene(environment, 12f);
        var scene = builder.Build();
        var data = ProbeBaker.Bake(scene, Grid, Settings(relight: false), null, TestContext.Current.CancellationToken).Data;
        Assert.Null(data.Relight);
        Assert.Equal(ProbeBaker.Hash(scene, Grid, Settings(relight: false)), data.BakeHash);
        // The static hash holds the sun and the sky: a later hour is another bake.
        Assert.NotEqual(Convert.ToHexString(scene.ContentHash), Convert.ToHexString(Scene(environment, 17f).Build().ContentHash));
    }

    private static (Node3D Root, DayNightCycle Cycle, LightProbeVolume Volume) VolumeScene(bool relight, string name = "Probes")
    {
        var root = new Node3D { Name = "Root" };
        root.AddChild(new MeshInstance3D { Mesh = new PlaneMesh { Size = new Vector2(20f, 20f) }, Position = new Vector3(0f, -3f, 0f) });
        var cycle = new DayNightCycle { Name = "Cycle", TimeOfDay = 12f, Latitude = Latitude, DayOfYear = Day };
        root.AddChild(cycle);
        cycle.Apply();
        var volume = new LightProbeVolume { Name = name, Size = new Vector3(4f), ProbeSpacing = new Vector3(2f), RaysPerProbe = 32, Bounces = 1, Relight = relight, RelightRays = 8 };
        root.AddChild(volume);
        return (root, cycle, volume);
    }

    [Fact]
    public void TheTimeOfDayIsNotPartOfARelightableHash()
    {
        var (_, cycle, volume) = VolumeScene(relight: true);
        volume.Bake(cancellation: TestContext.Current.CancellationToken);
        Assert.NotNull(volume.Data!.Relight);
        Assert.True(volume.IsBakeCurrent());
        cycle.TimeOfDay = 17f;
        cycle.Apply();
        Assert.True(volume.IsBakeCurrent());

        // A static volume under the same cycle goes stale as the sun moves.
        var (_, staticCycle, staticVolume) = VolumeScene(relight: false);
        staticVolume.Bake(cancellation: TestContext.Current.CancellationToken);
        staticCycle.TimeOfDay = 17f;
        staticCycle.Apply();
        Assert.False(staticVolume.IsBakeCurrent());
    }

    [Fact]
    public void ANewSunPathMakesARelightableBakeStale()
    {
        foreach (var change in new Action<DayNightCycle>[] { c => c.Latitude = 10f, c => c.DayOfYear = 80, c => c.NorthDegrees = 30f })
        {
            var (_, cycle, volume) = VolumeScene(relight: true);
            volume.Bake(cancellation: TestContext.Current.CancellationToken);
            Assert.True(volume.IsBakeCurrent());
            change(cycle);
            Assert.False(volume.IsBakeCurrent());
        }

        // Relight data read from a file is not kept: a relightable volume needs its bake in memory.
        var (_, _, reloaded) = VolumeScene(relight: true);
        reloaded.Bake(cancellation: TestContext.Current.CancellationToken);
        reloaded.Data!.Relight = null;
        Assert.False(reloaded.IsBakeCurrent());
    }

    [Fact]
    public void RelightWithoutACycleWarnsAndStaysStatic()
    {
        var name = "NoCycle-" + Guid.NewGuid().ToString("N");
        var root = new Node3D { Name = "Root" };
        root.AddChild(new MeshInstance3D { Mesh = new PlaneMesh { Size = new Vector2(20f, 20f) }, Position = new Vector3(0f, -3f, 0f) });
        var volume = new LightProbeVolume { Name = name, Size = new Vector3(4f), ProbeSpacing = new Vector3(2f), RaysPerProbe = 32, Bounces = 1, Relight = true };
        root.AddChild(volume);
        var sink = new MemoryLogSink { Levels = Log.Level.Warning };
        Log.AddSink(sink);
        try
        {
            volume.Bake(cancellation: TestContext.Current.CancellationToken);
            Assert.True(volume.IsBakeCurrent());
        }
        finally
        {
            Log.RemoveSink(sink);
        }

        Assert.Single(sink.Snapshot(), e => e.Message.Contains(name, StringComparison.Ordinal) && e.Message.Contains("no DayNightCycle", StringComparison.Ordinal));
        Assert.Null(volume.Data!.Relight);
        Assert.Null(volume.ResolveSettings().SunPath);
    }

    // The key closest to `hours`.
    private static int KeyNear(float hours)
    {
        var best = 0;
        for (var k = 1; k < ProbeSunPath.Keys; k++)
            if (MathF.Abs(Path.KeyHour(k) - hours) < MathF.Abs(Path.KeyHour(best) - hours))
                best = k;
        return best;
    }

    // Each stored hit of probe p: (key visibilities, hit point, normal, leaf).
    private static IEnumerable<(ulong Keys, Vector3 Point, Vector3 Normal, bool Leaf)> Hits(ProbeRelightData data, int p)
    {
        var rotation = ProbeBaker.RandomRotation(data.Seed, p, ProbeRelightData.RecordPass);
        var i = data.HitStart[p];
        for (var bits = data.HitMask[p]; bits != 0; bits &= bits - 1, i++)
        {
            var r = BitOperations.TrailingZeroCount(bits);
            var dir = Vector3.Transform(SphericalHarmonics.FibonacciDirection(r, data.Rays), rotation);
            var hit = data.Hits[i];
            var leaf = ProbeRelightData.HitIsLeaf(hit);
            var n = leaf ? -dir : ProbeRelightData.HitNormal(hit);
            yield return (data.SunKeys[i], data.Positions[p] + dir * ProbeRelightData.HitDistance(hit) + (leaf ? Vector3.Zero : n * 0.02f), n, leaf);
        }
    }

    [Fact]
    public void ThePathTableSeesTheWallsShadow()
    {
        // A probe east of the red wall (x 5.8 … 6.2, z −10 … 10, 6 m high): at 16:00 the sun is in the west, about 37° up,
        // so the wall shades the floor to its east for about 8 m.
        var environment = Environment();
        var probe = new ProbeGrid(ProbeLayout.Box, new Vector3(9f, 1f, 2f), Vector3.One, 1, 1, 1, []);
        var settings = Settings(relight: true) with { RelightRays = 64 };
        var data = ProbeBaker.Bake(Scene(environment, 12f).Build(excludeLighting: true), probe, settings, null, TestContext.Current.CancellationToken).Data;
        var relight = data.Relight!;
        var key = KeyNear(16f);
        var sun = Path.SunDirection(Path.KeyHour(key));
        Assert.True(sun.X < -0.5f, $"The sun at {Path.KeyHour(key):F2} h is not in the west: {sun}.");
        int shaded = 0, open = 0;
        foreach (var (keys, point, normal, leaf) in Hits(relight, 0))
        {
            if (leaf || normal.Y < 0.9f || point.Y > 0.1f || point.X < 6.3f || point.Z < -3f)
                continue; // floor hits east of the wall, clear of the white wall's end
            // Where the ray to the sun reaches the wall's east face: under its top, the point is shaded.
            var t = (6.2f - point.X) / sun.X;
            var y = point.Y + sun.Y * t;
            var z = point.Z + sun.Z * t;
            var visibility = ProbeRelightData.KeyVisibility(keys, key);
            if (y < 5.7f && MathF.Abs(z) < 9.5f)
            {
                Assert.Equal(0f, visibility);
                shaded++;
            }
            else if (y > 6.3f || MathF.Abs(z) > 10.5f)
            {
                Assert.InRange(visibility, 1f - 1f / 15f, 1f);
                open++;
            }
        }

        Assert.True(shaded > 0 && open > 0, $"{shaded} shaded and {open} open floor hits");
    }

    [Fact]
    public void ThePathTableHoldsTheCanopysTransmittance()
    {
        var tree = TreeMesh.Generate(TreePresets.Load("Bush 1"), 2, MainframeEngine.Trees.TreeStyle.Realistic);
        var builder = new ProbeBakeSceneBuilder();
        AddQuad(builder, new(-16, 0, -16), new(-16, 0, 16), new(16, 0, 16), new(16, 0, -16), Vector3.UnitY, new Vector3(0.4f));
        builder.AddTreeInstance(tree, null, new FoliageMaterial3D(), Transform3D.Identity);
        var scene = builder.Build(excludeLighting: true);
        var probe = new ProbeGrid(ProbeLayout.Box, new Vector3(0.6f, 0.3f, 0.4f), Vector3.One, 1, 1, 1, []);
        var data = ProbeBaker.Bake(scene, probe, Settings(relight: true) with { RelightRays = 64 }, null, TestContext.Current.CancellationToken).Data;
        var ctx = new ProbeTraceContext(scene.InstanceCount);
        var partial = 0;
        var checkedKeys = 0;
        foreach (var (keys, point, normal, leaf) in Hits(data.Relight!, 0))
        {
            for (var k = 0; k < ProbeSunPath.Keys; k++)
            {
                var direction = Path.SunDirection(Path.KeyHour(k));
                if (!leaf && Vector3.Dot(normal, direction) <= 0f)
                    continue;
                var expected = scene.SunTransmittance(point, direction, ctx);
                var stored = ProbeRelightData.KeyVisibility(keys, k);
                Assert.InRange(stored, expected - 0.5f / 15f - 1e-4f, expected + 0.5f / 15f + 1e-4f);
                if (expected is > 0.05f and < 0.95f)
                    partial++;
                checkedKeys++;
            }
        }

        Assert.True(checkedKeys > 100, $"{checkedKeys} keys checked");
        Assert.True(partial > 0, "no key saw the canopy's partial transmittance");
    }
}

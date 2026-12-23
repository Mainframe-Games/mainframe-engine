using System.Numerics;
using System.Runtime.InteropServices;

namespace MainframeEngine.Tests.Lighting;

/// <summary>
/// ADR 0306: unshadowed point and spot lights leave the lights UBO and are binned into the view's froxel clusters
/// (<see cref="LightClusters"/>). The binning is checked through the buffer the shaders read: every point a light
/// reaches, looked up as <c>light_clusters.slang</c> does, lists that light.
/// </summary>
public sealed class LightClusterTests
{
    private static PerspectiveCamera Camera() => new()
    {
        Position = new Vector3(0, 12, 20),
        Forward = Vector3.Normalize(new Vector3(0, -0.6f, -1f)),
        AspectRatio = 16f / 9f,
        FieldOfView = 60f,
        Near = 0.1f,
        Far = 500f,
    };

    private static PointLight Lamp(float x, float z, float range = 6f) =>
        new() { Position = new Vector3(x, 1f, z), Range = range, CastsShadows = false };

    private static (LightClusters Clusters, byte[] Buffer, int Count) Build(LightEnvironment lights, PerspectiveCamera camera)
    {
        var clusters = new LightClusters();
        var buffer = new byte[LightClusters.BufferSize];
        var count = clusters.Build(lights, camera.ViewMatrix, camera.ProjectionMatrix, buffer);
        return (clusters, buffer, count);
    }

    // clusterAt in light_clusters.slang, on the CPU: the cluster index of a world position, or -1 behind the camera.
    private static int ClusterAt(byte[] buffer, Vector3 p)
    {
        var f = MemoryMarshal.Cast<byte, float>(buffer.AsSpan(0, LightClusters.HeaderSize));
        var clip = p.X * Row(f, 0) + p.Y * Row(f, 1) + p.Z * Row(f, 2) + Row(f, 3);
        if (clip.W <= 0f)
            return -1;
        var depth = Vector4.Dot(new Vector4(p, 1f), Row(f, 4));
        var x = Math.Clamp((int)MathF.Floor((clip.X / clip.W * 0.5f + 0.5f) * LightClusters.GridX), 0, LightClusters.GridX - 1);
        var y = Math.Clamp((int)MathF.Floor((clip.Y / clip.W * 0.5f + 0.5f) * LightClusters.GridY), 0, LightClusters.GridY - 1);
        var z = Math.Clamp((int)MathF.Floor(MathF.Log2(MathF.Max(depth, 1e-6f)) * f[20] + f[21]), 0, LightClusters.GridZ - 1);
        return (z * LightClusters.GridY + y) * LightClusters.GridX + x;
    }

    private static Vector4 Row(ReadOnlySpan<float> f, int row) => new(f[row * 4], f[row * 4 + 1], f[row * 4 + 2], f[row * 4 + 3]);

    // The light indices one cluster lists.
    private static List<int> Lights(byte[] buffer, int cluster)
    {
        var record = BitConverter.ToUInt32(buffer, LightClusters.RecordsOffset + cluster * 4);
        var offset = (int)(record & 0xFFFFF);
        var count = (int)(record >> LightClusters.CountShift);
        var list = new List<int>();
        for (var k = 0; k < count; k++)
            list.Add(BitConverter.ToUInt16(buffer, LightClusters.ItemsOffset + (offset + k) * 2));
        return list;
    }

    private static int TotalItems(byte[] buffer)
    {
        var total = 0;
        for (var c = 0; c < LightClusters.ClusterCount; c++)
            total += (int)(BitConverter.ToUInt32(buffer, LightClusters.RecordsOffset + c * 4) >> LightClusters.CountShift);
        return total;
    }

    // Is p on screen (inside the clip volume) for camera?
    private static bool Visible(PerspectiveCamera camera, Vector3 p)
    {
        var clip = Vector4.Transform(new Vector4(p, 1f), camera.ViewMatrix * camera.ProjectionMatrix);
        return clip.W > 0f && MathF.Abs(clip.X) <= clip.W && MathF.Abs(clip.Y) <= clip.W && clip.Z >= 0f && clip.Z <= clip.W;
    }

    [Fact]
    public void TheClustersDoNotDependOnTheWorkers()
    {
        var env = new LightEnvironment();
        for (var i = 0; i < 700; i++)
        {
            env.PointLights.Add(Lamp(i % 30 * 3 - 45, i / 30 * -4, 3f + i % 5));
            env.SpotLights.Add(new SpotLight { Position = new Vector3(i % 25 * 4 - 50, 4f, i / 25 * -4), Direction = -Vector3.UnitY, Range = 7f, CastsShadows = false });
        }

        var camera = Camera();
        using var jobs = new JobScheduler(0, "Cluster test");
        var expected = new byte[LightClusters.BufferSize];
        var count = new LightClusters(jobs).Build(env, camera.ViewMatrix, camera.ProjectionMatrix, expected);
        Assert.InRange(count, 200, 1399);
        jobs.WorkerCount = 5;
        var clusters = new LightClusters(jobs);
        for (var repeat = 0; repeat < 5; repeat++)
        {
            var buffer = new byte[LightClusters.BufferSize];
            Assert.Equal(count, clusters.Build(env, camera.ViewMatrix, camera.ProjectionMatrix, buffer));
            Assert.Equal(expected, buffer);
        }
    }

    [Fact]
    public void EveryVisiblePointALightReachesListsIt()
    {
        var env = new LightEnvironment();
        var lights = new List<Light>();
        for (var x = -40; x <= 40; x += 8)
            for (var z = -60; z <= 10; z += 10)
                lights.Add(Lamp(x, z));
        lights.Add(new SpotLight { Position = new Vector3(3, 6, -4), Direction = Vector3.Normalize(new Vector3(0.3f, -1f, 0.2f)), Range = 10f, OuterConeAngle = 30f, InnerConeAngle = 20f, CastsShadows = false });
        lights.Add(new SpotLight { Position = new Vector3(-6, 2, 0), Direction = Vector3.UnitX, Range = 8f, OuterConeAngle = 70f, CastsShadows = false });
        foreach (var light in lights)
            env.AddLight(light);
        var camera = Camera();
        var (_, buffer, count) = Build(env, camera);
        Assert.True(count > 20, $"only {count} lights in view");

        // Light index → light: the lights are packed in point-then-spot list order, positions first.
        var f = MemoryMarshal.Cast<byte, float>(buffer.AsSpan(LightClusters.LightsOffset));
        var indexOf = new Dictionary<Vector3, int>();
        for (var i = 0; i < count; i++)
            indexOf[new Vector3(f[i * 16], f[i * 16 + 1], f[i * 16 + 2])] = i;

        var random = new Random(301);
        var checkedPoints = 0;
        foreach (var light in lights)
        {
            var range = light is PointLight p ? p.Range : ((SpotLight)light).Range;
            for (var n = 0; n < 400; n++)
            {
                var offset = new Vector3(random.NextSingle() * 2 - 1, random.NextSingle() * 2 - 1, random.NextSingle() * 2 - 1) * range;
                if (offset.Length() >= range)
                    continue;
                if (light is SpotLight spot && Vector3.Dot(Vector3.Normalize(offset), Vector3.Normalize(spot.Direction)) < MathF.Cos(float.DegreesToRadians(spot.OuterConeAngle)))
                    continue; // outside the cone: the light gives no light there
                var point = light.Position + offset;
                if (!Visible(camera, point))
                    continue;
                Assert.True(indexOf.TryGetValue(light.Position, out var index), $"light at {light.Position} reaches a visible point but is not in the buffer");
                var cluster = ClusterAt(buffer, point);
                Assert.Contains(index, Lights(buffer, cluster));
                checkedPoints++;
            }
        }

        Assert.True(checkedPoints > 1000, $"only {checkedPoints} visible points checked");
    }

    [Fact]
    public void LightsOutsideTheViewAreInNoCluster()
    {
        var env = new LightEnvironment();
        env.AddLight(Lamp(0, 60));         // behind the camera
        env.AddLight(Lamp(0, -900));       // beyond the far plane
        env.AddLight(Lamp(400, -20, 3f));  // far off to the side
        var (_, buffer, count) = Build(env, Camera());

        Assert.Equal(0, count);
        Assert.Equal(0, TotalItems(buffer));
        Assert.Equal(0u, BitConverter.ToUInt32(buffer, LightClusters.CountOffset));
    }

    [Fact]
    public void ASmallLightCoversFewClusters()
    {
        var env = new LightEnvironment();
        env.AddLight(Lamp(0, -20, 1f));
        var (_, buffer, count) = Build(env, Camera());

        Assert.Equal(1, count);
        var items = TotalItems(buffer);
        Assert.InRange(items, 1, 12);
    }

    [Fact]
    public void ShadowedAndDarkLightsAreNotClustered()
    {
        var env = new LightEnvironment();
        env.AddLight(new PointLight { Position = new Vector3(0, 1, -10), Range = 6f, CastsShadows = true }); // casts shadows: the UBO's
        env.AddLight(new PointLight { Position = new Vector3(2, 1, -10), Range = 6f, CastsShadows = false, Intensity = 0f });
        env.AddLight(Lamp(-2, -10));
        var (_, _, count) = Build(env, Camera());

        Assert.Equal(1, count);
        Assert.Equal(1, env.ClusteredLightCount);
    }

    [Fact]
    public void UnshadowedLightsLeaveTheUboWithoutASelection()
    {
        var env = new LightEnvironment();
        var unshadowed = Lamp(0, 0);
        var caster = new PointLight { Position = new Vector3(5, 1, 0), Range = 6f, CastsShadows = true };
        env.AddLight(unshadowed);
        env.AddLight(caster);

        // No SelectLights (tree-less code): the UBO prefix still holds the caster, and only it.
        Assert.Equal(1, env.ShadedPointCount);
        Assert.Same(caster, env.PointLights[0]);

        // Past the UBO limit the casters are selected among themselves; the unshadowed lights never take a slot.
        for (var n = 0; n < 40; n++)
            env.AddLight(Lamp(n * 3f, 5f));
        env.SelectLights(Vector3.Zero);
        Assert.Equal(1, env.ShadedPointCount);
        Assert.Same(caster, env.PointLights[0]);
    }

    [Fact]
    public void ABuildAllocatesNothing()
    {
        var env = new LightEnvironment();
        for (var x = -40; x <= 40; x += 4)
            for (var z = -60; z <= 10; z += 5)
                env.AddLight(Lamp(x, z));
        env.AddLight(new SpotLight { Position = new Vector3(0, 6, -10), Range = 10f, CastsShadows = false });
        var camera = Camera();
        var view = camera.ViewMatrix;
        var projection = camera.ProjectionMatrix;
        var clusters = new LightClusters();
        var buffer = new byte[LightClusters.BufferSize];
        clusters.Build(env, view, projection, buffer); // warm-up

        var count = 0;
        var allocated = AllocationGate.SmallestWindow(() => count = clusters.Build(env, view, projection, buffer));

        Assert.True(count > 100);
        Assert.Equal(0, allocated);
    }
}

using System.Numerics;

namespace MainframeEngine.Tests.Lighting;

/// <summary>
/// #311 (ADR 0310): the incremental re-bake of the probes near changed geometry. A 13 × 3 × 13 box volume at 2 m over a
/// floor is baked without a tower, then a 4 m tower (2 × 2 m, x 3…5, z −1…1) is added and only the probes near it are
/// re-baked; they are checked against a full bake of the scene with the tower, and every other probe against the old bake.
/// </summary>
public class ProbeRebakeTests
{
    private const int Per = LightProbeData.CoefficientsPerProbe;

    private static readonly ProbeGrid Grid = new(ProbeLayout.Box, new Vector3(-12f, 0.5f, -12f), new Vector3(2f), 13, 3, 13, []);
    private static readonly Aabb Tower = new(new Vector3(3f, 0f, -1f), new Vector3(5f, 4f, 1f));
    private static readonly ProbeSunPath Path = new(40f, 172, 0f);

    private static void AddQuad(ProbeBakeSceneBuilder builder, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 facing, Vector3 albedo)
    {
        if (Vector3.Dot(Vector3.Cross(b - a, c - a), facing) < 0f)
            (b, d) = (d, b);
        builder.AddTriangles([a, b, c, d], [0, 1, 2, 0, 2, 3], albedo);
    }

    private static void AddBlock(ProbeBakeSceneBuilder builder, Aabb box, Vector3 albedo)
    {
        Vector3 P(int x, int y, int z) => new(x == 0 ? box.Min.X : box.Max.X, y == 0 ? box.Min.Y : box.Max.Y, z == 0 ? box.Min.Z : box.Max.Z);
        AddQuad(builder, P(0, 0, 0), P(1, 0, 0), P(1, 0, 1), P(0, 0, 1), -Vector3.UnitY, albedo);
        AddQuad(builder, P(0, 1, 0), P(1, 1, 0), P(1, 1, 1), P(0, 1, 1), Vector3.UnitY, albedo);
        AddQuad(builder, P(0, 0, 0), P(0, 1, 0), P(0, 1, 1), P(0, 0, 1), -Vector3.UnitX, albedo);
        AddQuad(builder, P(1, 0, 0), P(1, 1, 0), P(1, 1, 1), P(1, 0, 1), Vector3.UnitX, albedo);
        AddQuad(builder, P(0, 0, 0), P(1, 0, 0), P(1, 1, 0), P(0, 1, 0), -Vector3.UnitZ, albedo);
        AddQuad(builder, P(0, 0, 1), P(1, 0, 1), P(1, 1, 1), P(0, 1, 1), Vector3.UnitZ, albedo);
    }

    // A sunlit grey floor (64 × 64 m) under a uniform sky, with or without the tower.
    private static ProbeBakeScene Scene(bool tower, bool relight = false)
    {
        var builder = new ProbeBakeSceneBuilder
        {
            SunDirection = Vector3.Normalize(new Vector3(0.4f, 0.8f, 0.3f)),
            SunRadiance = new Vector3(3f),
            Sky = ShL2Rgb.Uniform(new Vector3(0.5f, 0.6f, 0.8f)),
        };
        AddQuad(builder, new(-32, 0, -32), new(-32, 0, 32), new(32, 0, 32), new(32, 0, -32), Vector3.UnitY, new Vector3(0.5f));
        if (tower)
            AddBlock(builder, Tower, new Vector3(0.8f, 0.3f, 0.2f));
        return builder.Build(excludeLighting: relight);
    }

    private static ProbeBakeSettings Settings(bool relight = false) => new()
    {
        RaysPerProbe = 128,
        BounceRays = 64,
        Bounces = 2,
        SunPath = relight ? Path : null,
        RelightRays = 16,
    };

    private static LightProbeData Bake(bool tower, bool relight = false) =>
        ProbeBaker.Bake(Scene(tower, relight), Grid, Settings(relight), null, TestContext.Current.CancellationToken).Data;

    private static void Run(ProbeRebaker rebaker)
    {
        // Each frame waits for its batch, so the loop ends on progress, not on how fast the runner's workers are.
        for (var i = 0; i < 10_000 && !rebaker.IsIdle; i++)
        {
            rebaker.Frame();
            rebaker.WaitForBatch();
        }

        Assert.True(rebaker.IsIdle);
    }

    // The probes the tower's re-bake takes, and those of them whose 27 neighbours are all re-baked too.
    private static (bool[] Work, bool[] Interior) Region()
    {
        var box = LightProbeVolume.RebakeRegion(Tower, Grid);
        var work = new bool[Grid.ProbeCount];
        for (var z = 0; z < Grid.CountZ; z++)
            for (var y = 0; y < Grid.CountY; y++)
                for (var x = 0; x < Grid.CountX; x++)
                {
                    var p = Grid.Position(x, y, z, 0f);
                    work[Grid.Index(x, y, z)] = p.X >= box.Min.X && p.X <= box.Max.X && p.Y >= box.Min.Y && p.Y <= box.Max.Y && p.Z >= box.Min.Z && p.Z <= box.Max.Z;
                }

        var interior = new bool[Grid.ProbeCount];
        for (var z = 0; z < Grid.CountZ; z++)
            for (var y = 0; y < Grid.CountY; y++)
                for (var x = 0; x < Grid.CountX; x++)
                {
                    var all = true;
                    for (var dz = -1; dz <= 1; dz++)
                        for (var dy = -1; dy <= 1; dy++)
                            for (var dx = -1; dx <= 1; dx++)
                            {
                                int nx = x + dx, ny = y + dy, nz = z + dz;
                                if ((uint)nx < Grid.CountX && (uint)ny < Grid.CountY && (uint)nz < Grid.CountZ)
                                    all &= work[Grid.Index(nx, ny, nz)];
                            }

                    interior[Grid.Index(x, y, z)] = all;
                }

        return (work, interior);
    }

    private static float Visibility(ReadOnlySpan<float> c, int p) =>
        SphericalHarmonics.L1Irradiance(c[p * Per], new Vector3(c[p * Per + 1], c[p * Per + 2], c[p * Per + 3]), Vector3.UnitY);

    private static float BounceLuminance(ReadOnlySpan<float> c, int p, Vector3 n)
    {
        var o = p * Per;
        var rgb = new Vector3(
            SphericalHarmonics.L1Irradiance(c[o + 4], new Vector3(c[o + 5], c[o + 6], c[o + 7]), n),
            SphericalHarmonics.L1Irradiance(c[o + 8], new Vector3(c[o + 9], c[o + 10], c[o + 11]), n),
            SphericalHarmonics.L1Irradiance(c[o + 12], new Vector3(c[o + 13], c[o + 14], c[o + 15]), n));
        return 0.2126f * rgb.X + 0.7152f * rgb.Y + 0.0722f * rgb.Z;
    }

    [Fact]
    public void TheRegionGrowsByItsHeightAndOneSpacing()
    {
        var grown = LightProbeVolume.RebakeRegion(Tower, Grid);
        Assert.Equal(Tower.Min - new Vector3(6f), grown.Min); // 4 m tall, 2 m spacing
        Assert.Equal(Tower.Max + new Vector3(6f), grown.Max);
        var flat = new Aabb(Vector3.Zero, new Vector3(10f, 0.5f, 10f));
        Assert.Equal(-new Vector3(4f), LightProbeVolume.RebakeRegion(flat, Grid).Min); // at least one spacing, plus one
    }

    [Fact]
    public void ATowerDarkensTheProbesNearItAsAFullBakeDoes()
    {
        var before = Bake(tower: false);
        var old = before.Coefficients.ToArray();
        var full = Bake(tower: true).Coefficients.ToArray();
        using var jobs = new JobScheduler(2, "Rebake test");
        var rebaker = new ProbeRebaker(before, jobs) { ProbesPerFrame = 16 };
        var (work, interior) = Region();
        var marked = rebaker.Mark(LightProbeVolume.RebakeRegion(Tower, Grid));
        Assert.Equal(work.Count(w => w), marked);
        rebaker.Begin(Scene(tower: true), Settings());
        Run(rebaker);

        var now = before.Coefficients;
        Assert.Equal(1, rebaker.WorkSetsCompleted);
        Assert.True(rebaker.MostProbesPerBatch <= 16);
        Assert.Equal(3 * ((marked + 15) / 16), rebaker.BatchesScheduled); // visibility + two bounce passes
        var checkedInterior = 0;
        for (var p = 0; p < Grid.ProbeCount; p++)
        {
            if (!work[p])
            {
                // Far from the tower: the old bake, exactly.
                Assert.True(now.Slice(p * Per, Per).SequenceEqual(old.AsSpan(p * Per, Per)), $"Probe {p} outside the region changed.");
                continue;
            }

            if (!interior[p])
                continue;
            // Every neighbour re-baked: the visibility is the full bake's (same rays, same fix-up, same blur).
            checkedInterior++;
            Assert.True(MathF.Abs(Visibility(now, p) - Visibility(full, p)) < 1e-3f,
                $"Probe {p}: visibility {Visibility(now, p):F4}, a full bake {Visibility(full, p):F4}.");
        }

        Assert.True(checkedInterior > 20, $"Only {checkedInterior} interior probes.");

        // The ground probe beside the tower's west face: the tower takes a share of its sky and bounces the sun into it
        // (the probes near the walls read the tower's lit red face).
        var beside = Grid.Index(7, 0, 6); // (2, 0.5, 0): 1 m from the west face
        Assert.True(Visibility(now, beside) < Visibility(old, beside) - 0.05f,
            $"Beside the tower the sky visibility {Visibility(now, beside):F3} is not below the open floor's {Visibility(old, beside):F3}.");
        var east = Vector3.UnitX;
        var bounce = BounceLuminance(now, beside, east);
        var fullBounce = BounceLuminance(full, beside, east);
        Assert.True(MathF.Abs(bounce - fullBounce) < 0.25f * fullBounce, $"Bounce towards the tower {bounce:F4}, a full bake {fullBounce:F4}.");
    }

    [Fact]
    public void ProbesNowInsideTheTowerTakeTheirNeighbours()
    {
        var before = Bake(tower: false);
        using var jobs = new JobScheduler(2, "Rebake test");
        var rebaker = new ProbeRebaker(before, jobs);
        rebaker.Mark(LightProbeVolume.RebakeRegion(Tower, Grid));
        rebaker.Begin(Scene(tower: true), Settings());
        Run(rebaker);
        var inside = Grid.Index(8, 0, 6); // (4, 0.5, 0): inside the tower
        var c = before.Coefficients;
        for (var k = 0; k < Per; k++)
            Assert.True(float.IsFinite(c[inside * Per + k]));
        Assert.True(Visibility(c, inside) < 0.9f, $"The probe inside the tower sees {Visibility(c, inside):F3} of the sky.");
    }

    [Fact]
    public void ARegionMarkedDuringAWorkSetWaitsForTheNext()
    {
        var before = Bake(tower: false);
        using var jobs = new JobScheduler(1, "Rebake test");
        var rebaker = new ProbeRebaker(before, jobs) { ProbesPerFrame = 8 };
        var first = rebaker.Mark(new Aabb(new Vector3(-12.5f, 0f, -12.5f), new Vector3(-7.5f, 1f, -7.5f)));
        Assert.Equal(9, first); // 3 × 3 ground probes
        rebaker.Begin(Scene(tower: false), Settings());
        Assert.Equal(9, rebaker.WorkCount);
        rebaker.Frame();
        Assert.Equal(1, rebaker.Mark(new Aabb(new Vector3(-12.5f, 0f, -12.5f), new Vector3(-11.5f, 1f, -11.5f)))); // in the set: marked again
        Assert.Throws<InvalidOperationException>(() => rebaker.Begin(Scene(tower: false), Settings()));
        Run(rebaker);
        Assert.Equal(1, rebaker.MarkedCount);
        rebaker.Begin(Scene(tower: false), Settings());
        Assert.Equal(1, rebaker.WorkCount);
        Run(rebaker);
        Assert.Equal(2, rebaker.WorkSetsCompleted);
    }

    [Fact]
    public void ARelightableBakeReRecordsTheRegionsHits()
    {
        var before = Bake(tower: false, relight: true);
        var oldRelight = before.Relight!;
        var full = Bake(tower: true, relight: true).Relight!;
        using var jobs = new JobScheduler(2, "Rebake test");
        var rebaker = new ProbeRebaker(before, jobs);
        var (work, _) = Region();
        rebaker.Mark(LightProbeVolume.RebakeRegion(Tower, Grid));
        rebaker.Begin(Scene(tower: true, relight: true), Settings(relight: true));
        Run(rebaker);
        Assert.Equal(1, rebaker.WorkSetsCompleted);

        var relight = before.Relight!;
        Assert.NotSame(oldRelight, relight);
        Assert.Equal(relight.Hits.Length, relight.HitStart[^1]);
        for (var p = 0; p < Grid.ProbeCount; p++)
        {
            var source = work[p] ? full : oldRelight;
            Assert.Equal(source.Valid[p], relight.Valid[p]);
            Assert.Equal(source.HitMask[p], relight.HitMask[p]);
            var n = relight.HitStart[p + 1] - relight.HitStart[p];
            Assert.True(relight.Hits.AsSpan(relight.HitStart[p], n).SequenceEqual(source.Hits.AsSpan(source.HitStart[p], n)), $"Probe {p}'s hits.");
            Assert.True(relight.SunKeys.AsSpan(relight.HitStart[p], n).SequenceEqual(source.SunKeys.AsSpan(source.HitStart[p], n)), $"Probe {p}'s sun keys.");
        }

        // The old relight data is untouched (a relighter in flight still reads it).
        Assert.True(oldRelight.Valid.All(v => v));
    }

    [Fact]
    public void InvalidateRebakesTheVolumeInTheTree()
    {
        var tree = new SceneTree { EditMode = true };
        var root = new Node3D { Name = "Scene" };
        root.AddChild(new MeshInstance3D { Mesh = new PlaneMesh { Size = new Vector2(40f, 40f) } });
        var volume = new LightProbeVolume
        {
            Position = new Vector3(0f, 2.5f, 0f),
            Size = new Vector3(16f, 4f, 16f),
            ProbeSpacing = new Vector3(2f),
            RaysPerProbe = 64,
            Bounces = 1,
            RebakeProbesPerFrame = 8,
        };
        root.AddChild(volume);
        tree.Root.AddChild(root);
        volume.Bake(cancellation: TestContext.Current.CancellationToken);
        var data = volume.Data!;
        var hash = data.BakeHash;
        var old = data.Coefficients.ToArray();
        var rebaked = 0;
        volume.Rebaked += () => rebaked++;

        // A 4 m tower at the centre: the probe 1 m from its face loses sky.
        root.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(2f, 4f, 2f) }, Position = new Vector3(0f, 2f, 0f) });
        volume.Invalidate(new Aabb(new Vector3(-1f, 0f, -1f), new Vector3(1f, 4f, 1f)));
        Assert.True(volume.IsRebaking);
        var uploaded = false;
        for (var i = 0; i < 20_000 && volume.IsRebaking; i++)
        {
            Thread.Sleep(1);
            tree.Tick(new GameTime { DeltaTime = 1f / 60f });
            uploaded |= volume.TakeDirtySlices(out _, out _, out var visibility) && visibility;
        }

        Assert.False(volume.IsRebaking);
        Assert.Equal(1, rebaked);
        Assert.True(uploaded);
        Assert.Same(data, volume.Data);
        Assert.Equal(hash, data.BakeHash); // a re-bake is not a full bake
        var grid = data.Grid;
        var beside = grid.Index(5, 0, 4); // (2, 0.5, 0)
        Assert.True(Visibility(data.Coefficients, beside) < Visibility(old, beside) - 0.05f,
            $"Beside the tower {Visibility(data.Coefficients, beside):F3}, before {Visibility(old, beside):F3}.");
        Assert.True(volume.Rebaker!.BatchesScheduled > 1);
        tree.Shutdown();
    }
    [Fact]
    public void ARelitVolumeHandsTheRegionToANewRelighter()
    {
        var tree = new SceneTree();
        var root = new Node3D { Name = "Root" };
        root.AddChild(new MeshInstance3D { Mesh = new PlaneMesh { Size = new Vector2(40f, 40f) } });
        var cycle = new DayNightCycle { Name = "Cycle", TimeOfDay = 12f, Latitude = 40f, DayOfYear = 172 };
        root.AddChild(cycle);
        cycle.Apply();
        var volume = new LightProbeVolume
        {
            Position = new Vector3(0f, 2.5f, 0f),
            Size = new Vector3(12f, 4f, 12f),
            ProbeSpacing = new Vector3(2f),
            RaysPerProbe = 64,
            Bounces = 1,
            Relight = true,
            RelightRays = 16,
        };
        root.AddChild(volume);
        tree.Root.AddChild(root);
        volume.Bake(cancellation: TestContext.Current.CancellationToken);

        void Tick()
        {
            volume.Relighter?.Complete();
            tree.Tick(new GameTime { DeltaTime = 1f / 60f });
        }

        for (var i = 0; i < 1000 && (volume.Relighter is null || !volume.Relighter.IsIdle); i++)
            Tick();
        var relight = volume.Data!.Relight!;
        Assert.Same(relight, volume.Relighter!.Data);

        root.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(2f, 4f, 2f) }, Position = new Vector3(0f, 2f, 0f) });
        volume.Invalidate(new Aabb(new Vector3(-1f, 0f, -1f), new Vector3(1f, 4f, 1f)));
        for (var i = 0; i < 20_000 && (volume.IsRebaking || !volume.Relighter!.IsIdle); i++)
        {
            Thread.Sleep(1);
            Tick();
        }

        Assert.False(volume.IsRebaking);
        Assert.NotSame(relight, volume.Data.Relight);
        Assert.Same(volume.Data.Relight, volume.Relighter!.Data); // the relight restarted from the re-recorded hits
        Assert.True(volume.Relighter.IsIdle);
        var inside = volume.Data.Grid.Index(3, 0, 3); // (0, 0.5, 0): inside the tower
        Assert.False(volume.Data.Relight!.Valid[inside]);
        tree.Shutdown();
    }

    // #485: a rolling 64 m terrain and a few boxes under a box volume, in a tree.
    private static (SceneTree Tree, Node3D Root, Terrain3D Terrain) TerrainScene()
    {
        var tree = new SceneTree { EditMode = true };
        var root = new Node3D { Name = "Scene" };
        var data = TerrainData.Create(TerrainProfile.Realistic, 64, 1f, 16);
        data.SetHeightsFrom(static (x, z) => 0.5f * MathF.Sin(x * 0.3f) * MathF.Cos(z * 0.2f));
        var terrain = new Terrain3D { Name = "Terrain", Data = data, Position = new Vector3(-32f, 0f, -32f) };
        root.AddChild(terrain);
        var box = new BoxMesh { Size = new Vector3(1f, 2f, 1f) };
        for (var i = 0; i < 16; i++)
            root.AddChild(new MeshInstance3D { Mesh = box, Position = new Vector3(-10f + i % 4 * 6f, 1f, -10f + i / 4 * 6f) });
        tree.Root.AddChild(root);
        return (tree, root, terrain);
    }

    [Fact]
    public void ACaptureWithKeptTerrainCopiesRebakesTheSameProbes()
    {
        var cancel = TestContext.Current.CancellationToken;
        var (tree, root, terrain) = TerrainScene();
        var settings = Settings();
        var cache = new ProbeBakeSceneBuilder.TerrainCache();
        var before = ProbeBakeSceneBuilder.Capture(root, terrainCache: cache).Replay().Build();
        Assert.Equal((1, 1), (cache.Reads, cache.Builds));

        // The tower lands: the next capture reads the meshes again, and neither copies the terrain nor rebuilds its proxy.
        root.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(2f, 4f, 2f) }, Position = new Vector3(4f, 2f, 0f) });
        var kept = ProbeBakeSceneBuilder.Capture(root, terrainCache: cache).Replay().Build();
        Assert.Equal((1, 1), (cache.Reads, cache.Builds));
        var fresh = ProbeBakeSceneBuilder.Capture(root).Replay().Build(); // the path before #485
        Assert.Equal(fresh.ContentHash, kept.ContentHash);

        var a = ProbeBaker.Bake(before, Grid, settings, null, cancel).Data;
        var b = ProbeBaker.Bake(before, Grid, settings, null, cancel).Data;
        Assert.True(a.Coefficients.SequenceEqual(b.Coefficients));
        foreach (var (probes, scene) in new[] { (a, fresh), (b, kept) })
        {
            var rebaker = new ProbeRebaker(probes) { ProbesPerFrame = 32 };
            Assert.True(rebaker.Mark(LightProbeVolume.RebakeRegion(Tower, Grid)) > 0);
            rebaker.Begin(scene, settings);
            Run(rebaker);
        }

        Assert.True(a.Coefficients.SequenceEqual(b.Coefficients));

        // An edit of the terrain is read again; a moved terrain keeps the copies and rebuilds the proxy.
        terrain.Data!.SetHeights(new Rect2I(8, 8, 1, 1), [3f]);
        var edited = ProbeBakeSceneBuilder.Capture(root, terrainCache: cache).Replay().Build();
        Assert.Equal((2, 2), (cache.Reads, cache.Builds));
        Assert.Equal(ProbeBakeSceneBuilder.Capture(root).Replay().Build().ContentHash, edited.ContentHash);
        Assert.NotEqual(kept.ContentHash, edited.ContentHash);
        terrain.Position += new Vector3(0f, 1f, 0f);
        var moved = ProbeBakeSceneBuilder.Capture(root, terrainCache: cache).Replay().Build();
        Assert.Equal((2, 3), (cache.Reads, cache.Builds));
        Assert.Equal(ProbeBakeSceneBuilder.Capture(root).Replay().Build().ContentHash, moved.ContentHash);
        tree.Shutdown();
    }

    [Fact]
    public void RepeatedInvalidatesCopyTheTerrainOnce()
    {
        var (tree, root, terrain) = TerrainScene();
        var volume = new LightProbeVolume
        {
            Position = new Vector3(0f, 2.5f, 0f),
            Size = new Vector3(8f, 4f, 8f),
            ProbeSpacing = new Vector3(2f),
            RaysPerProbe = 32,
            Bounces = 1,
        };
        root.AddChild(volume);
        volume.Bake(cancellation: TestContext.Current.CancellationToken);

        void Rebake()
        {
            volume.Invalidate(new Aabb(new Vector3(-1f, 0f, -1f), new Vector3(1f, 2f, 1f)));
            for (var i = 0; i < 20_000 && volume.IsRebaking; i++)
            {
                Thread.Sleep(1);
                tree.Tick(new GameTime { DeltaTime = 1f / 60f });
            }

            Assert.False(volume.IsRebaking);
        }

        // The main thread's capture copies terrain cells once, however many re-bakes follow and however large the terrain.
        for (var i = 0; i < 3; i++)
            Rebake();
        Assert.Equal(3, volume.Rebaker!.WorkSetsCompleted);
        Assert.Equal((1, 1), (volume.RebakeTerrain!.Reads, volume.RebakeTerrain.Builds));
        terrain.Data!.SetHeights(new Rect2I(30, 30, 1, 1), [1f]);
        Rebake();
        Assert.Equal((2, 2), (volume.RebakeTerrain.Reads, volume.RebakeTerrain.Builds));
        tree.Shutdown();
    }
}

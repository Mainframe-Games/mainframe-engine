using System.Numerics;

namespace MainframeEngine.Tests.Water;

/// <summary>G8c.11, ADR 0298: <see cref="Ocean3D"/>'s clipmap grid and its water queries.</summary>
public sealed class Ocean3DTests : IDisposable
{
    private readonly SceneTree _tree = new(new ServerRegistry());
    private readonly Node3D _scene = new() { Name = "Scene" };

    public Ocean3DTests()
    {
        _tree.ChangeScene(_scene);
        _tree.Root.SetSize(new Vector2(1280f, 720f));
    }

    public void Dispose()
    {
        _tree.Shutdown();
        _tree.Servers.Dispose();
    }

    private Camera3D AddCamera(Vector3 position)
    {
        var camera = new Camera3D { Name = "Camera", Position = position, Fov = 50f, Current = true };
        _scene.AddChild(camera);
        return camera;
    }

    private Ocean3D AddOcean()
    {
        var ocean = new Ocean3D { Name = "Ocean" };
        _scene.AddChild(ocean);
        return ocean;
    }

    private static IEnumerable<MultiMeshInstance3D> Patches(Ocean3D ocean) => ocean.Children.OfType<MultiMeshInstance3D>();

    // Instances a patch draws: a hidden variant draws none.
    private static int Drawn(MultiMeshInstance3D patch) => patch.Visible ? patch.Multimesh!.DrawnInstanceCount : 0;

    [Fact]
    public void Ocean3DDrawsEveryLevelOnceUnderALowCamera()
    {
        AddCamera(new Vector3(3f, 3f, -7f));
        var ocean = AddOcean();
        Assert.Equal(0, ocean.FirstDrawnLevel);
        Assert.Equal(12, ocean.LevelCount); // 0.25 m × 2¹¹ × 64 cells ≥ 20 km
        Assert.Equal(12, Patches(ocean).Sum(Drawn));
        Assert.Equal(1, Patches(ocean).Single(p => p.Name == "Patch").Multimesh!.DrawnInstanceCount);
        Assert.All(Patches(ocean), p => Assert.Same(Ocean3D.DefaultMaterial, p.MaterialOverride));
        Assert.Contains(ocean, _tree.Root.World3D.Water.Bodies);
    }

    [Fact]
    public void Ocean3DSkipsLevelsBelowPixelSize()
    {
        // 2300 m at 50° over 720 px: a pixel straight below covers 2.99 m, so cells under 0.75 m (0.25 and 0.5) go.
        AddCamera(new Vector3(0f, 2300f, 0f));
        var ocean = AddOcean();
        Assert.Equal(2, ocean.FirstDrawnLevel);
        Assert.Equal(10, Patches(ocean).Sum(Drawn));
    }

    [Fact]
    public void UpdateGridAllocatesNothingWhileTheCameraFliesAndZooms()
    {
        var camera = AddCamera(new Vector3(0f, 50f, 0f));
        var ocean = AddOcean();
        for (var warm = 0; warm < 2; warm++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var f = 0; f < 240; f++)
            {
                camera.Position = new Vector3(f * 7.3f, 50f * MathF.Pow(60f, MathF.Sin(f / 240f * MathF.PI)), f * 2.1f);
                ocean.UpdateGrid();
            }

            if (warm == 1)
                Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        }
    }

    [Fact]
    public void Ocean3DGridIsNotSaved()
    {
        var ocean = AddOcean();
        ocean.Owner = _scene;
        Assert.NotEmpty(Patches(ocean));
        Assert.All(Patches(ocean), p => Assert.Null(p.Owner));
        var json = System.Text.Encoding.UTF8.GetString(SceneSaver.ToJson(_scene));
        Assert.Contains("Ocean3D", json, StringComparison.Ordinal);
        Assert.DoesNotContain("Ring", json, StringComparison.Ordinal);
        Assert.DoesNotContain("MultiMesh", json, StringComparison.Ordinal);
    }

    [Fact]
    public void LevelsNestWithoutGapsOrOverlaps()
    {
        var camera = AddCamera(new Vector3(0f, 3f, 0f));
        var ocean = AddOcean();
        var cells = 4 * ocean.PatchQuads;
        var random = new Random(3);
        for (var step = 0; step < 50; step++)
        {
            camera.Position = new Vector3((float)random.NextDouble() * 400f - 200f, 3f, (float)random.NextDouble() * 400f - 200f);
            ocean.UpdateGrid();

            // Every level's ring hole is exactly the next finer level's square.
            var levels = Patches(ocean)
                .SelectMany(p => p.Multimesh!.Transforms.Take(Drawn(p)).Select(t => (Variant: p.Name, t)))
                .OrderBy(l => l.t.Basis.X.X).ToArray();
            Assert.Equal("Patch", levels[0].Variant);
            for (var i = 1; i < levels.Length; i++)
            {
                var inner = levels[i - 1].t;
                var outer = levels[i].t;
                var s = outer.Basis.X.X;
                Assert.Equal(2f * inner.Basis.X.X, s, 4);
                var variant = int.Parse(levels[i].Variant.AsSpan(4), System.Globalization.CultureInfo.InvariantCulture) - 1;
                var holeMinX = outer.Origin.X + (-cells / 2 + cells / 4 + (variant & 1)) * s;
                var holeMinZ = outer.Origin.Z + (-cells / 2 + cells / 4 + (variant >> 1)) * s;
                Assert.Equal(inner.Origin.X - cells / 2 * inner.Basis.X.X, holeMinX, 2);
                Assert.Equal(inner.Origin.Z - cells / 2 * inner.Basis.X.X, holeMinZ, 2);
            }
        }
    }

    [Fact]
    public void APatchHasAHoleAndMeetsTheCoarserLevelWithoutSkirts()
    {
        const int cells = 16, half = cells / 2, hole = cells / 2;
        var full = Ocean3D.BuildPatch(cells, -1, -1, 50f).GetSurface(0);
        var ring = Ocean3D.BuildPatch(cells, cells / 4 + 1, cells / 4, 50f).GetSurface(0);
        Assert.Equal(cells * cells * 2, full.Indices.Length / 3);
        Assert.Equal((cells * cells - hole * hole) * 2, ring.Indices.Length / 3);
        Assert.All(full.Custom0!, c => Assert.Equal(new Vector4(50f, 0f, 0f, 0f), c));

        // No skirts (#296): every vertex is on the surface and no triangle faces down.
        foreach (var surface in new[] { full, ring })
        {
            Assert.All(surface.Positions, v => Assert.Equal(0f, v.Y));
            var p = surface.Positions;
            for (var t = 0; t < surface.Indices.Length; t += 3)
            {
                var normal = Vector3.Cross(p[surface.Indices[t + 1]] - p[surface.Indices[t]], p[surface.Indices[t + 2]] - p[surface.Indices[t]]);
                Assert.True(normal.Y >= 0f, $"triangle {t / 3} faces down");
            }
        }

        // The outer edge is the coarser level's grid (even cells), filtered as the coarser level (normal length 2); the
        // hole's edge is this level's own (normal length 1).
        static bool OnOuterEdge(Vector3 v) => MathF.Max(MathF.Abs(v.X), MathF.Abs(v.Z)) == half;
        for (var v = 0; v < full.Positions.Length; v++)
        {
            if (!OnOuterEdge(full.Positions[v]))
                continue;
            Assert.Equal(0f, full.Positions[v].X % 2f);
            Assert.Equal(0f, full.Positions[v].Z % 2f);
            Assert.Equal(2f, full.Normals[v].Length());
        }

        // The finer level in the ring's hole (cells 5..12 in X, 4..11 in Z: centred at (1, 0), half the scale): its
        // outer edge's vertices are the hole edge's, so the seam has no crack and both sides get the same waves.
        var holeCentre = new Vector3(1f, 0f, 0f);
        var holeEdge = new HashSet<Vector3>();
        for (var v = 0; v < ring.Positions.Length; v++)
        {
            var d = ring.Positions[v] - holeCentre;
            if (MathF.Max(MathF.Abs(d.X), MathF.Abs(d.Z)) != hole / 2f)
                continue;
            holeEdge.Add(ring.Positions[v]);
            Assert.Equal(1f, ring.Normals[v].Length());
        }

        var fineEdge = full.Positions.Where(OnOuterEdge).Select(v => v / 2f + holeCentre).ToHashSet();
        Assert.Equal(4 * hole, holeEdge.Count);
        Assert.True(holeEdge.SetEquals(fineEdge), "the finer level's outer edge is not the hole's edge");
    }

    [Fact]
    public void QueriesAnswerTheWaveHeightOverTheSea()
    {
        AddCamera(new Vector3(0f, 20f, 0f));
        _scene.AddChild(new WorldEnvironment { Name = "Environment", WindDirection = new Vector3(1f, 0f, 0.5f) });
        var ocean = AddOcean();
        ocean.Position = new Vector3(0f, 2f, 0f);
        _tree.AdvanceShaderTime(17.25);

        var water = _tree.Root.World3D.Water;
        var point = new Vector3(31f, 0f, -12f);
        Assert.True(water.TrySample(point, out var sample));
        var expected = 2f + OceanWaves.From(Ocean3D.DefaultMaterial, _tree.Root.World3D.Environment).HeightAt(new Vector2(31f, -12f), 17.25);
        Assert.Equal(expected, sample.SurfaceHeight, 4);
        Assert.NotEqual(2f, sample.SurfaceHeight);
        Assert.Equal(ocean.FallbackDepth, sample.ColumnDepth);
        Assert.Equal(Vector3.Zero, sample.Flow);
        Assert.False(water.TrySample(new Vector3(30_000f, 0f, 0f), out _)); // beyond the extent

        // A material that does not displace: the flat sea level.
        ocean.Material = new WaterMaterial3D { WaveHeight = 1.5f };
        Assert.Equal(2f, water.SurfaceHeightAt(point));
    }
}

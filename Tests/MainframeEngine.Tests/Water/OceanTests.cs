using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Physics;

namespace MainframeEngine.Tests.Water;

/// <summary>G8c.11, ADR 0298: the clipmap grid of an <see cref="Ocean"/> and its water queries.</summary>
public sealed class OceanTests : IDisposable
{
    private readonly PhysicsHarness3D _h = new();

    public OceanTests() => _h.Tree.Root.SetSize(new Vector2(1280f, 720f));

    private World World => _h.Tree.World;

    private WaterQueries Water => World.Resource<WaterQueries>();

    public void Dispose() => _h.Dispose();

    private Entity AddCamera(Vector3 position) => World.Spawn(new LocalTransform(position), default(GlobalTransform), new CameraView { Fov = 50f });

    private (OceanSurface Surface, Entity[] Parts) AddOcean(out Entity entity, float seaLevel = 0f)
    {
        entity = World.Spawn(new LocalTransform(new Vector3(0f, seaLevel, 0f)), new Ocean());
        _h.Run(1);
        return World.Oceans.Of(entity);
    }

    // Levels a part draws: a hidden one draws none.
    private int Drawn(Entity part)
    {
        ref readonly var look = ref World.Read<MultiMeshInstance>(part);
        return look.Visible ? look.Instances.Value!.DrawnInstanceCount : 0;
    }

    [Fact]
    public void EveryLevelIsDrawnOnceUnderALowCamera()
    {
        var before = EntityScene.FromWorld(World).Prefab.Count;
        AddCamera(new Vector3(3f, 3f, -7f));
        var (sea, parts) = AddOcean(out _);
        Assert.Equal((0, 12), (sea.FirstLevel, sea.LevelCount)); // 0.25 m × 2¹¹ × 64 cells ≥ 20 km
        Assert.Equal(12, parts.Sum(Drawn));
        Assert.Equal(1, Drawn(parts[0])); // the full patch in the middle; the others are rings
        Assert.All(parts, p => Assert.Same(OceanSurface.DefaultMaterial, World.Read<MultiMeshInstance>(p).Material.Value));
        Assert.Contains(sea, Water.Bodies);
        Assert.Equal(before + 2, EntityScene.FromWorld(World).Prefab.Count); // the camera and the sea: the grid is not saved
    }

    [Fact]
    public void LevelsBelowPixelSizeAreSkipped()
    {
        // 2300 m at 50° over 720 px: a pixel straight below covers 2.99 m, so cells under 0.75 m (0.25 and 0.5) go.
        AddCamera(new Vector3(0f, 2300f, 0f));
        var (sea, parts) = AddOcean(out _);
        Assert.Equal(2, sea.FirstLevel);
        Assert.Equal(10, parts.Sum(Drawn));
    }

    [Fact]
    public void TheGridAllocatesNothingWhileTheCameraFliesAndZooms()
    {
        var (sea, _) = AddOcean(out _);
        void Flight()
        {
            for (var f = 0; f < 240; f++)
                sea.Update(new Vector3(f * 7.3f, 50f * MathF.Pow(60f, MathF.Sin(f / 240f * MathF.PI)), f * 2.1f), 50f, 720f);
        }

        Flight(); // warm-up: every level drawn and skipped once
        Assert.Equal(0, AllocationGate.SmallestWindow(Flight));
    }

    [Fact]
    public void LevelsNestWithoutGapsOrOverlaps()
    {
        var (sea, _) = AddOcean(out _);
        var cells = 4 * sea.Settings.PatchQuads;
        var random = new Random(3);
        for (var step = 0; step < 50; step++)
        {
            sea.Update(new Vector3((float)random.NextDouble() * 400f - 200f, 3f, (float)random.NextDouble() * 400f - 200f), 50f, 720f);

            // Every level's ring hole is exactly the next finer level's square.
            var levels = Enumerable.Range(0, OceanSurface.Variants)
                .Where(sea.IsUsed)
                .SelectMany(v => sea.Part(v).Transforms.Take(sea.Part(v).DrawnInstanceCount).Select(t => (Part: v, t)))
                .OrderBy(l => l.t.Basis.X.X).ToArray();
            Assert.Equal(0, levels[0].Part);
            for (var i = 1; i < levels.Length; i++)
            {
                var inner = levels[i - 1].t;
                var outer = levels[i].t;
                var s = outer.Basis.X.X;
                Assert.Equal(2f * inner.Basis.X.X, s, 4);
                var variant = levels[i].Part - 1;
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
        var full = OceanSurface.BuildPatch(cells, -1, -1, 50f).GetSurface(0);
        var ring = OceanSurface.BuildPatch(cells, cells / 4 + 1, cells / 4, 50f).GetSurface(0);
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
        var environment = new SceneEnvironment { WindDirection = new Vector3(1f, 0f, 0.5f) };
        World.SetResource(environment);
        AddOcean(out var sea, seaLevel: 2f);
        _h.Tree.AdvanceShaderTime(17.25);

        var point = new Vector3(31f, 0f, -12f);
        Assert.True(Water.TrySample(point, out var sample));
        var expected = 2f + OceanWaves.Under(OceanSurface.DefaultMaterial, environment).HeightAt(new Vector2(31f, -12f), _h.Tree.ShaderTime);
        Assert.Equal(expected, sample.SurfaceHeight, 4);
        Assert.NotEqual(2f, sample.SurfaceHeight);
        Assert.Equal(World.Read<Ocean>(sea).FallbackDepth, sample.ColumnDepth);
        Assert.Equal(Vector3.Zero, sample.Flow);
        Assert.False(Water.TrySample(new Vector3(30_000f, 0f, 0f), out _)); // beyond the extent

        // A material that does not displace: the flat sea level.
        World.Get<Ocean>(sea).Material = ResourceHandle.Of(new WaterMaterial3D { WaveHeight = 1.5f });
        _h.Run(1);
        Assert.Equal(2f, Water.SurfaceHeightAt(point));
    }
}

using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Physics;
using MainframeEngine.Tests.Terrain;

namespace MainframeEngine.Tests.Water;

/// <summary><see cref="Rivers.Carve"/>, <see cref="Rivers.Uncarve"/>, <see cref="Rivers.LastCarve"/> and <see cref="Rivers.FitToTerrain"/>.</summary>
public sealed class RiverCarveTests : IDisposable
{
    private readonly PhysicsHarness3D _h = new();

    private World World => _h.Tree.World;

    private Rivers Rivers => World.Resource<Rivers>();

    public void Dispose() => _h.Dispose();

    private TerrainGround AddTerrain(Func<float, float, float> height)
    {
        var data = TerrainData.Create(TerrainProfile.Realistic, 32, 0.5f, 16);
        data.CollisionMode = TerrainCollisionMode.None;
        data.SetHeightsFrom(height);
        return _h.AddTerrain(data);
    }

    // A straight river along −Z at x = 16 from z = 28 to z = 4, surface at y = 1.8: 4 m wide, 0.6 m deep.
    private Entity AddStraightRiver(float surface = 1.8f)
    {
        var river = World.Spawn(new LocalTransform(new Vector3(16, surface, 28)), new River(ResourceHandle.Of(RiverBuilderTests.StraightCurve(length: 24f, width: 4f, depth: 0.6f))));
        _h.Run(1);
        return river;
    }

    private string IdOf(Entity river) => World.Read<River>(river).CarveId.ToString();

    private static float Stored(TerrainData data, float x, float z)
    {
        var i = (int)MathF.Round(x / data.VertexSpacing);
        var j = (int)MathF.Round(z / data.VertexSpacing);
        return data.Heights[j * data.VerticesPerSide + i];
    }

    [Fact]
    public void TheChannelIsAParabolaWithBlendedBanks()
    {
        var terrain = AddTerrain((_, _) => 2f);
        var data = terrain.Data;
        var river = AddStraightRiver();

        Assert.True(Rivers.Carve(river));
        Assert.NotNull(Rivers.LastCarve?.Edit);
        Assert.NotEmpty(IdOf(river));
        var step = data.HeightStep;

        // Channel: lip = surface + ShoreLift = 1.85; h = lip − (D + lift)(1 − x²).
        Assert.Equal(1.85f - 0.65f, Stored(data, 16f, 16f), step);
        Assert.Equal(1.85f - 0.65f * 0.75f, Stored(data, 17f, 16f), step);  // x = 0.5
        Assert.Equal(1.85f - 0.65f * 0.75f, Stored(data, 15f, 16f), step);  // symmetric
        Assert.Equal(1.85f, Stored(data, 18f, 16f), step);                  // the ribbon's edge
        // Bank: smoothstep from the lip to the ground over BankWidth (2 m).
        Assert.Equal(1.925f, Stored(data, 19f, 16f), step);                 // halfway
        Assert.Equal(2f, Stored(data, 20f, 16f), step);
        Assert.Equal(2f, Stored(data, 25f, 16f), step);
        // Past the downstream end (z = 4) the channel closes: 1 m beyond is halfway up the bank, 2 m beyond is ground.
        Assert.Equal(1.925f, Stored(data, 16f, 3f), step);
        Assert.Equal(2f, Stored(data, 16f, 2f), step);

        // The bed meets the surface just inside the ribbon (x² = D / (D + lift) ≈ 0.96²) and is under water before that.
        var water = World.Resource<WaterQueries>();
        Assert.True(terrain.HeightAt(17.8f, 16f) < Rivers.Of(river)!.SurfaceHeightAtOffset(12f) + 1.8f);
        Assert.True(water.WaterDepthAt(new Vector3(16f, 1.5f, 16f)) > 0.5f);
        Assert.True(terrain.HeightAt(16f, 16f) < water.SurfaceHeightAt(new Vector3(16f, 0f, 16f)) - 0.5f);
    }

    [Fact]
    public void UncarveAndUndoRestoreTheHeightsBitForBit()
    {
        var terrain = AddTerrain(TerrainDataTests.Hills);
        var data = terrain.Data;
        var before = data.Heights.ToArray();
        var river = AddStraightRiver(surface: 1f);
        World.Read<River>(river).Curve.Value!.SetPointPosition(1, new Vector3(-6, -0.5f, -22)); // a bend and a drop

        Assert.True(Rivers.Carve(river));
        Assert.NotEqual(before, data.Heights.ToArray());
        var edit = Rivers.LastCarve!.Edit!;
        edit.Undo();
        Assert.Equal(before, data.Heights.ToArray());
        edit.Redo();
        Assert.NotEqual(before, data.Heights.ToArray());

        var id = IdOf(river);
        Assert.True(Rivers.Uncarve(river));
        Assert.Equal(before, data.Heights.ToArray());
        Assert.Equal("", IdOf(river));
        Assert.Null(data.GetCarveRecord(id));
        Assert.False(Rivers.Uncarve(river));
    }

    [Fact]
    public void CarvingAgainStartsFromTheUncarvedGround()
    {
        var terrain = AddTerrain(TerrainDataTests.Hills);
        var data = terrain.Data;
        var original = data.Heights.ToArray();
        var river = AddStraightRiver(surface: 1f);

        Rivers.Carve(river);
        var once = data.Heights.ToArray();
        Assert.True(Rivers.Carve(river));
        Assert.Equal(once, data.Heights.ToArray());

        // Moving the river and re-carving equals carving the moved river into the original ground.
        World.Get<LocalTransform>(river).Translation.X += 3f;
        _h.Run(1);
        Assert.True(Rivers.Carve(river));
        var moved = data.Heights.ToArray();
        Assert.True(Rivers.Uncarve(river));
        Assert.Equal(original, data.Heights.ToArray());
        Assert.True(Rivers.Carve(river));
        Assert.Equal(moved, data.Heights.ToArray());
    }

    [Fact]
    public void ARiverFindsTheTerrainUnderItOrIsTold()
    {
        AddTerrain((_, _) => 2f);
        var data = TerrainData.Create(TerrainProfile.Realistic, 32, 0.5f, 16);
        data.CollisionMode = TerrainCollisionMode.None;
        data.SetHeightsFrom((_, _) => 2f);
        _h.AddTerrain(data, out var other, new Vector3(0, 0, -20)); // the lower half of the river is over both
        var river = AddStraightRiver();
        Assert.True(Rivers.Carve(river, other));
        Assert.NotNull(data.GetCarveRecord(IdOf(river)));
        Assert.True(Rivers.Uncarve(river, other));
        Assert.True(Rivers.Carve(river));
        Assert.Null(data.GetCarveRecord(IdOf(river)));
        Assert.True(Rivers.Uncarve(river));

        World.Get<LocalTransform>(river).Translation = new Vector3(100, 2, 100); // off the maps
        _h.Run(1);
        Assert.False(Rivers.Carve(river));
        Assert.False(Rivers.Carve(river, other));
    }

    [Fact]
    public void FitToTerrainPutsThePointsUnderTheGround()
    {
        var terrain = AddTerrain((_, z) => 7f + 0.1f * z); // the river runs from z = 28 down to z = 4
        var river = AddStraightRiver(surface: 5f);
        Assert.True(Rivers.FitToTerrain(river, 0.3f));
        var curve = World.Read<River>(river).Curve.Value!;
        for (var i = 0; i < curve.PointCount; i++)
        {
            var world = curve.GetPointPosition(i) + new Vector3(16, 5, 28);
            Assert.Equal(terrain.HeightAt(world.X, world.Z) - 0.3f, world.Y, 1e-3f);
        }

        // Carved, the surface runs 0.3 m under the old ground with banks 0.05 m above it.
        Assert.True(Rivers.Carve(river));
        Assert.Equal(7f + 0.1f * 16f - 0.25f, terrain.HeightAt(18f, 16f), 0.02f);
    }

    [Fact]
    public void CarveRecordsRoundTripThroughTheLayerFolder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "mf-carve", Guid.NewGuid().ToString("N"));
        try
        {
            var data = TerrainData.Create(TerrainProfile.Realistic, 32, 0.5f, 16);
            data.SetHeightsFrom(TerrainDataTests.Hills);
            var heights = new float[12 * 7];
            var rect = new Rect2I(5, 9, 12, 7);
            data.GetHeights(rect, heights);
            data.SetCarveRecord("abc", new TerrainCarveRecord(rect, heights));
            data.SaveLayers(folder);
            Assert.True(File.Exists(Path.Combine(folder, "carve_abc.json")));

            var loaded = new TerrainData
            {
                SizeMeters = 32,
                VertexSpacing = 0.5f,
                ChunkMeters = 16,
                LayerFolder = folder,
            };
            var record = loaded.GetCarveRecord("abc")!;
            Assert.Equal(rect, record.Rect);
            Assert.Equal(heights, record.Heights);

            // Saving loaded data into another folder carries records it never read along.
            var other = Path.Combine(folder, "moved");
            var reloaded = new TerrainData { SizeMeters = 32, VertexSpacing = 0.5f, ChunkMeters = 16, LayerFolder = folder };
            reloaded.EnsureLoaded();
            reloaded.SaveLayers(other);
            Assert.True(File.Exists(Path.Combine(other, "carve_abc.json")));

            data.SetCarveRecord("abc", null);
            data.SaveLayers(folder);
            Assert.False(File.Exists(Path.Combine(folder, "carve_abc.json")));
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void ACarveChangeUndoesAndRedoesHeightsRecordAndId()
    {
        var terrain = AddTerrain((_, _) => 2f);
        var data = terrain.Data;
        var river = AddStraightRiver();
        var ground = data.Heights.ToArray();

        Assert.True(Rivers.Carve(river));
        var carve = Rivers.LastCarve!;
        var id = IdOf(river);
        var carved = data.Heights.ToArray();
        carve.Undo();
        Assert.Equal(ground, data.Heights.ToArray());
        Assert.Equal("", IdOf(river));
        Assert.Null(data.GetCarveRecord(id));
        carve.Redo();
        Assert.Equal(carved, data.Heights.ToArray());
        Assert.Equal(id, IdOf(river));
        Assert.NotNull(data.GetCarveRecord(id));

        // Uncarve as a change too: undo brings the channel and its record back.
        Assert.True(Rivers.Uncarve(river));
        var uncarve = Rivers.LastCarve!;
        Assert.Equal(ground, data.Heights.ToArray());
        uncarve.Undo();
        Assert.Equal(carved, data.Heights.ToArray());
        Assert.Equal(id, IdOf(river));
        Assert.True(Rivers.Carve(river)); // the record is back: it starts from the ground as it was
        Assert.Equal(carved, data.Heights.ToArray());
    }
}

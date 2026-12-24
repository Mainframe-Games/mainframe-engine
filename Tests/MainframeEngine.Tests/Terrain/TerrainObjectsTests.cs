using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Physics;

namespace MainframeEngine.Tests.Terrain;

/// <summary>G8a.9: terrain objects — the id list, objects.json, and one copy of a prefab per object on the ground.</summary>
public sealed class TerrainObjectsTests : IDisposable
{
    private readonly PhysicsHarness3D _h = new();

    public void Dispose() => _h.Dispose();

    private static TerrainData Data()
    {
        var data = TerrainData.Create(TerrainProfile.Realistic, 32, 0.5f, 16);
        data.CollisionMode = TerrainCollisionMode.None;
        return data;
    }

    private World World => _h.Tree.World;

    // A root with a mesh below it, whose size tells the variants apart.
    private static EntityScene Rock(float size = 1f)
    {
        using var world = new World();
        var root = world.Spawn(LocalTransform.Identity, GlobalTransform.Identity);
        world.Spawn(LocalTransform.Identity, GlobalTransform.Identity, new Parent(root), new MeshInstance(ResourceHandle.Of<Mesh>(new BoxMesh { Size = new Vector3(size) })));
        return EntityScene.FromWorld(world);
    }

    private static ScatterObjectType RockType(float sink = 0f, params EntityScene[] prefabs) =>
        new() { Name = "rock", Prefabs = prefabs.Length > 0 ? prefabs : [Rock()], SinkMeters = sink };

    private Entity Of(Entity terrain, int id) => World.Resource<Terrains>().ObjectOf(terrain, id);

    private LocalTransform PlaceOf(Entity terrain, int id) => World.Read<LocalTransform>(Of(terrain, id));

    [Fact]
    public void IdsAreStableAndNeverReused()
    {
        var data = Data();
        Assert.Equal(1, data.NextObjectId);
        var a = data.AddObject(0, 4f, 4f);
        var b = data.AddObject(0, 8f, 4f, 90f, 1.5f);
        var c = data.AddObject(1, 12f, 4f);
        Assert.Equal([1, 2, 3], new[] { a, b, c });
        var removed = data.GetObject(b)!.Value;
        Assert.Equal(new TerrainObject(2, 0, 8f, 4f, 90f, 1.5f), removed);

        Assert.True(data.RemoveObject(b));
        Assert.False(data.RemoveObject(b));
        Assert.Null(data.GetObject(b));
        Assert.True(data.RemoveObject(c));
        Assert.Equal(4, data.AddObject(0, 1f, 1f)); // 3 was used: the next id never moves back

        Assert.True(data.RestoreObject(removed)); // undo of a removal: the same id
        Assert.False(data.RestoreObject(removed)); // already there
        Assert.Equal(removed, data.GetObject(2));
        Assert.Equal(5, data.NextObjectId);
        Assert.True(data.RestoreObject(new TerrainObject(9, 0, 2f, 2f, 0f, 1f))); // a redo past the counter moves it on
        Assert.Equal(10, data.NextObjectId);
        Assert.Equal([1, 4, 2, 9], data.Objects.Select(o => o.Id));
    }

    [Fact]
    public void TypesAreFoundByName()
    {
        var data = Data();
        data.ObjectTypes = [new ScatterObjectType { Name = "rock" }, new ScatterObjectType { Name = "stump" }];
        Assert.Equal(1, data.ObjectTypeIndex("stump"));
        Assert.Equal(-1, data.ObjectTypeIndex("crate"));
        data.ObjectTypes = null!;
        Assert.Empty(data.ObjectTypes);
    }

    [Fact]
    public void TheListSavesOnlyWhenChangedAndLoadsBack()
    {
        var folder = Directory.CreateTempSubdirectory("mf-objects").FullName;
        try
        {
            var data = Data();
            var file = Path.Combine(folder, "objects.json");
            data.SaveLayers(folder);
            Assert.False(File.Exists(file)); // never had an object: no file

            data.AddObject(0, 3.25f, 7.5f, 45f, 1.25f);
            data.AddObject(2, 10f, 11f);
            data.SaveLayers(folder);
            Assert.True(File.Exists(file));
            File.Delete(file);
            data.SaveLayers(folder);
            Assert.False(File.Exists(file)); // unchanged: not written again

            data.AddObject(1, 20f, 20f);
            data.SaveLayers(folder);
            var loaded = new TerrainData { SizeMeters = 32, VertexSpacing = 0.5f, ChunkMeters = 16, LayerFolder = folder };
            Assert.Equal(data.Objects, loaded.Objects);
            Assert.Equal(4, loaded.NextObjectId);

            // Every object removed: the file stays, for the next id.
            foreach (var id in loaded.Objects.Select(o => o.Id).ToArray())
                loaded.RemoveObject(id);
            loaded.SaveLayers(folder);
            var again = new TerrainData { SizeMeters = 32, VertexSpacing = 0.5f, ChunkMeters = 16, LayerFolder = folder };
            Assert.Empty(again.Objects);
            Assert.Equal(4, again.AddObject(0, 1f, 1f));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void SavingIntoANewFolderCarriesTheListOver()
    {
        var root = Directory.CreateTempSubdirectory("mf-objects-move").FullName;
        try
        {
            var first = Path.Combine(root, "a");
            var data = Data();
            data.AddObject(0, 5f, 5f);
            data.SaveLayers(first);
            var loaded = new TerrainData { SizeMeters = 32, VertexSpacing = 0.5f, ChunkMeters = 16, LayerFolder = first };
            loaded.EnsureLoaded(); // the layers are read; the list is not yet
            var second = Path.Combine(root, "b");
            loaded.SaveLayers(second);
            Assert.True(File.Exists(Path.Combine(second, "objects.json")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ABadFileIsReported()
    {
        var folder = Directory.CreateTempSubdirectory("mf-objects-bad").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "objects.json"), """{ "format": 1, "nextId": 2, "objects": [[5, 0, 1, 1, 0, 1]] }""");
            var data = new TerrainData { SizeMeters = 32, VertexSpacing = 0.5f, ChunkMeters = 16, LayerFolder = folder };
            Assert.Throws<InvalidDataException>(() => data.Objects);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void EveryObjectIsACopyOfItsPrefabOnTheGround()
    {
        var data = Data();
        data.SetHeightsFrom(TerrainDataTests.Hills);
        data.ObjectTypes = [RockType(sink: 0.2f)];
        var a = data.AddObject(0, 6f, 9f, 30f, 2f);
        var b = data.AddObject(0, 20f, 14f);
        var ground = _h.AddTerrain(data, out var terrain);

        Assert.Equal(2, World.CountOf<ScatteredObject>());
        var place = PlaceOf(terrain, a);
        Assert.Equal(0f, Vector3.Distance(new Vector3(6f, ground.HeightAt(6f, 9f) - 0.2f * 2f, 9f), place.Translation), 1e-4f);
        Assert.Equal(new Vector3(2f), place.Scale);
        Assert.Equal(0f, Vector3.Distance(Vector3.Transform(Vector3.UnitZ, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 6)), Vector3.Transform(Vector3.UnitZ, place.Rotation)), 1e-4f);
        Assert.Equal((b, terrain), (World.Read<ScatteredObject>(Of(terrain, b)).Id, World.Read<ScatteredObject>(Of(terrain, b)).Terrain));
        var mesh = Assert.Single(World.Hierarchy.ChildrenOf(Of(terrain, a)).ToArray());
        Assert.Equal(0f, Vector3.Distance(place.Translation, World.Read<GlobalTransform>(mesh).Translation), 1e-4f);
    }

    [Fact]
    public void ObjectsComeAndGoWithTheList()
    {
        var data = Data();
        data.ObjectTypes = [RockType()];
        _h.AddTerrain(data, out var terrain);
        var id = data.AddObject(0, 10f, 10f);
        _h.Run(1);
        var rock = Of(terrain, id);
        var mesh = World.Hierarchy.ChildrenOf(rock)[0];
        Assert.Equal(new Vector2(10f), new Vector2(PlaceOf(terrain, id).Translation.X, PlaceOf(terrain, id).Translation.Z));

        Assert.True(data.RemoveObject(id));
        _h.Run(1);
        Assert.True(Of(terrain, id).IsNull);
        Assert.False(World.IsAlive(rock));
        Assert.False(World.IsAlive(mesh));
        Assert.False(data.RemoveObject(id));
    }

    [Fact]
    public void HeightEditsPutObjectsBackOnTheGround()
    {
        var data = Data();
        data.ObjectTypes = [RockType(sink: 0.1f)];
        var id = data.AddObject(0, 12.3f, 7.7f);
        var far = data.AddObject(0, 30f, 30f);
        var ground = _h.AddTerrain(data, out var terrain);
        var flat = ground.HeightAt(12.3f, 7.7f) - 0.1f; // 0 m quantised to the 16-bit step, minus the sink
        Assert.Equal(flat, PlaceOf(terrain, id).Translation.Y, 5);

        ground.Edit.Begin(TerrainLayers.Height);
        var rect = new Rect2I(20, 10, 10, 10); // vertices 20..29 × 10..19: 10–14.5 m × 5–9.5 m
        var heights = new float[rect.Area];
        Array.Fill(heights, 3f);
        data.SetHeights(rect, heights);
        var record = ground.Edit.End();
        World.Get<LocalTransform>(Of(terrain, far)).Translation.Y = 50f; // moved by a system: an edit elsewhere leaves it alone
        _h.Run(1);
        Assert.Equal(ground.HeightAt(12.3f, 7.7f) - 0.1f, PlaceOf(terrain, id).Translation.Y, 4);
        Assert.Equal(2.9f, PlaceOf(terrain, id).Translation.Y, 2);
        Assert.Equal(50f, PlaceOf(terrain, far).Translation.Y);

        record.Undo();
        _h.Run(1);
        Assert.Equal(flat, PlaceOf(terrain, id).Translation.Y, 5);

        // Water lowers the bed: the object sinks with it.
        data.SetWaterDepthFrom((_, _) => 1f);
        _h.Run(1);
        Assert.Equal(ground.HeightAt(12.3f, 7.7f) - 0.1f, PlaceOf(terrain, id).Translation.Y, 4);
        Assert.True(PlaceOf(terrain, id).Translation.Y < -1f);
    }

    [Fact]
    public void VariantsComeFromTheIdAndTypeEditsSpawnAgain()
    {
        var data = Data();
        var type = RockType(0f, Rock(1f), Rock(2f));
        data.ObjectTypes = [type];
        for (var i = 0; i < 8; i++)
            data.AddObject(0, 2f + i * 3f, 5f);
        var ground = _h.AddTerrain(data, out var terrain);
        var variants = new HashSet<float>();
        foreach (var o in data.Objects)
        {
            var mesh = World.Hierarchy.ChildrenOf(Of(terrain, o.Id))[0];
            var size = World.Read<MeshInstance>(mesh).Mesh.Value!.Bounds.Size.X;
            Assert.Equal(TerrainGround.VariantHash(o.Id) % 2 == 0 ? 1f : 2f, size);
            variants.Add(size);
        }

        Assert.Equal(2, variants.Count); // eight ids use both

        var before = Of(terrain, 1);
        type.SinkMeters = 0.5f;
        _h.Run(1); // a change of the type spawns every copy again
        Assert.False(World.IsAlive(before));
        Assert.Equal(ground.HeightAt(2f, 5f) - 0.5f, PlaceOf(terrain, 1).Translation.Y, 5);

        data.ObjectTypes = [];
        _h.Run(1);
        Assert.True(Of(terrain, 1).IsNull); // no type: no entity, but the object stays
        Assert.Equal(8, data.Objects.Count);
    }
}

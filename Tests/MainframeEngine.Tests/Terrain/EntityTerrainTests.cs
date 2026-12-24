using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.RenderTests.Host;
using MainframeEngine.Tests.Physics;

namespace MainframeEngine.Tests.Terrain;

using Terrain = MainframeEngine.Ecs.Terrain;

/// <summary>Terrains of entities (docs/worlds/terrain.md#terrains-of-entities, ADR 0394). The geometry and the queries are those of <see cref="Terrain3DTests"/>: it is the same code.</summary>
[Collection(nameof(SerialAllocationGates))]
public sealed class EntityTerrainTests : IDisposable
{
    private readonly PhysicsHarness3D _h = new();

    private World World => _h.Tree.World;

    private Terrains Terrains => World.Resource<Terrains>();

    public void Dispose() => _h.Dispose();

    private static TerrainData Hills(int size = 64)
    {
        var data = TerrainData.Create(TerrainProfile.Realistic, size, 1f, 16);
        data.SetHeightsFrom(TerrainDataTests.Hills);
        return data;
    }

    private Entity Spawn(TerrainData data, Vector3 at = default) => World.Spawn(new LocalTransform(at), new Terrain(ResourceHandle.Of(data)));

    private int CountOf<T>()
        where T : unmanaged
    {
        var count = 0;
        foreach (var chunk in World.Query<T>())
            count += chunk.Count;
        return count;
    }

    private static EntityScene Rock()
    {
        var world = new World();
        var root = world.Spawn(new LocalTransform(Vector3.Zero), GlobalTransform.Identity, new MeshInstance(ResourceHandle.Of<Mesh>(new BoxMesh())));
        world.Spawn(new LocalTransform(Vector3.UnitY), GlobalTransform.Identity, new Parent(root));
        return EntityScene.FromWorld(world);
    }

    [Fact]
    public void ItShowsOneLevelPerChunkAndAnswersLikeTheNode()
    {
        var data = Hills();
        var at = new Vector3(-20, 3, 5);
        var entity = World.Spawn(new LocalTransform(at), new Terrain(ResourceHandle.Of(data)) { LodBias = 0.01f });
        Assert.Null(Terrains.Of(entity)); // from the next frame on
        _h.Run(1);

        var ground = Terrains.Of(entity)!;
        var node = _h.Add(new Terrain3D { Data = Hills(), Position = at, LodBias = 0.01f });
        Assert.Equal((1, node.ChunksPerSide, node.LodLevels), (Terrains.Count, ground.ChunksPerSide, ground.LodLevels));
        Assert.Equal(node.HeightAt(3.3f, 20.7f), ground.HeightAt(3.3f, 20.7f), 4);
        Assert.Same(ground, Terrains.At(3.3f, 20.7f));
        Assert.True(Terrains.TryGetHeight(3.3f, 20.7f, out var height));
        Assert.Equal(ground.HeightAt(3.3f, 20.7f), height);
        Assert.Null(Terrains.At(500, 0));
        Assert.False(Terrains.TryGetHeight(500, 0, out _));

        World.Spawn(new LocalTransform(at + new Vector3(0, 10, 0)), default(GlobalTransform), new CameraView());
        _h.Run(2);
        node.UpdateLods(new Vector3(0, 10, 0));
        for (var cz = 0; cz < ground.ChunksPerSide; cz++)
        {
            for (var cx = 0; cx < ground.ChunksPerSide; cx++)
            {
                Assert.Equal(node.GetChunkLod(cx, cz), ground.GetChunkLod(cx, cz));
                for (var level = 0; level < ground.LodLevels; level++)
                    Assert.Equal(level == ground.GetChunkLod(cx, cz), World.Get<MeshInstance>(Terrains.ChunkOf(entity, cx, cz, level)).Visible);
            }
        }

        Assert.NotEqual(0, ground.GetChunkLod(ground.ChunksPerSide - 1, ground.ChunksPerSide - 1));
    }

    [Fact]
    public void ItIsSolidFromTheFirstStepAndFollowsAnEditOfASystem()
    {
        var data = TerrainData.Create(TerrainProfile.Realistic, 32, 1f, 16);
        var entity = Spawn(data, new Vector3(-16, 2, -16));
        var ball = World.Spawn(new LocalTransform(new Vector3(0, 3, 0)), new Body3D(BodyMode.Dynamic), new Collider3D(new SphereShape3D { Radius = 0.5f }));
        _h.Run(120);
        Assert.Equal(2.5f, World.Get<LocalTransform>(ball).Translation.Y, 1);
        Assert.True(_h.Query.RayCast(new Vector3(5, 20, 5), new Vector3(5, -20, 5), out var hit));
        Assert.Equal(2f, hit.Position.Y, 2);

        Terrains.Of(entity)!.Data.SetHeightsFrom(static (_, _) => 4f);
        _h.Run(3);
        Assert.True(_h.Query.RayCast(new Vector3(5, 20, 5), new Vector3(5, -20, 5), out hit));
        Assert.Equal(6f, hit.Position.Y, 2);
    }

    [Fact]
    public void WaterComesAndGoesWithTheData()
    {
        var data = TerrainData.Create(TerrainProfile.Realistic, 32, 1f, 16);
        var entity = Spawn(data);
        _h.Run(1);
        Assert.True(Terrains.WaterOf(entity, 0, 0).IsNull);

        data.SetWaterDepthFrom(static (x, z) => x < 8 && z < 8 ? 0.5f : 0f);
        _h.Run(1);
        var water = Terrains.WaterOf(entity, 0, 0);
        Assert.True(World.Get<MeshInstance>(water).Visible);
        Assert.True(Terrains.WaterOf(entity, 1, 1).IsNull);
        Assert.Equal(0.5f, _h.Tree.Root.World3D.Water.WaterDepthAt(new Vector3(3, 0, 3)), 2);

        data.SetWaterDepthFrom(static (_, _) => 0f);
        _h.Run(1);
        Assert.False(World.IsAlive(water));
    }

    [Fact]
    public void TerrainsEdgeToEdgeJoin()
    {
        var left = Spawn(Hills(32));
        var right = Spawn(Hills(32), new Vector3(32, 0, 0));
        _h.Run(1);
        var (a, b) = (Terrains.Of(left)!, Terrains.Of(right)!);
        Assert.Same(b, a.NeighborPositiveX);
        Assert.Same(a, b.NeighborNegativeX);
        World.Despawn(right);
        _h.Run(1);
        Assert.Null(a.NeighborPositiveX);
        Assert.Equal(1, Terrains.Count);
    }

    [Fact]
    public void ObjectsAreEntitiesOfTheirPrefabAndFollowTheGround()
    {
        var data = TerrainData.Create(TerrainProfile.Realistic, 32, 1f, 16);
        data.ObjectTypes = [new ScatterObjectType { Name = "rock", Prefabs = [Rock()], SinkMeters = 0.25f }];
        var first = data.AddObject(0, 5, 6, 90, 2);
        var entity = Spawn(data, new Vector3(100, 1, 0));
        _h.Run(1);

        var rock = Terrains.ObjectOf(entity, first);
        Assert.Equal((first, entity), (World.Get<ScatteredObject>(rock).Id, World.Get<ScatteredObject>(rock).Terrain));
        Assert.Equal(0f, Vector3.Distance(new Vector3(105, 0.5f, 6), World.Get<GlobalTransform>(rock).Translation), 2);
        Assert.Equal(1, World.Hierarchy.ChildrenOf(rock).Length);

        data.SetHeightsFrom(static (_, _) => 3f);
        var second = data.AddObject(0, 10, 10, 0, 1);
        _h.Run(1);
        Assert.Equal(0f, Vector3.Distance(new Vector3(105, 3.5f, 6), World.Get<GlobalTransform>(rock).Translation), 2);
        Assert.False(Terrains.ObjectOf(entity, second).IsNull);

        data.RemoveObject(first);
        _h.Run(1);
        Assert.False(World.IsAlive(rock));
        Assert.True(Terrains.ObjectOf(entity, first).IsNull);
        World.Despawn(entity);
        _h.Run(1);
        Assert.Equal((0, 0), (CountOf<ScatteredObject>(), CountOf<MeshInstance>()));
    }

    [Fact]
    public void WithoutItsComponentOrWithOtherDataNothingIsLeftBehind()
    {
        var before = World.EntityCount;
        var data = Hills(32);
        data.FoliageTypes = [new FoliageType { Mesh = new BoxMesh(), Density = 1f, CullDistance = 100f }];
        data.SetWaterDepthFrom(static (x, _) => x < 5 ? 0.2f : 0f);
        var entity = Spawn(data);
        _h.Run(2);
        Assert.True(CountOf<MultiMeshInstance>() > 0);
        Assert.Equal(CountOf<MultiMeshInstance>(), CountOf<VisibilityRange>());

        World.Get<Terrain>(entity).Data = ResourceHandle.Of(TerrainData.Create(TerrainProfile.Realistic, 16, 1f, 16));
        _h.Run(1);
        Assert.Equal((0, 1), (CountOf<MultiMeshInstance>(), Terrains.Of(entity)!.ChunksPerSide));
        World.Remove<Terrain>(entity);
        _h.Run(1);
        Assert.Equal((before + 1, 0), (World.EntityCount, Terrains.Count));
    }

    [Fact]
    public void ASceneHoldsTheTerrainAndNotWhatShowsIt()
    {
        var before = EntityScene.FromWorld(World).Prefab.Count;
        var data = Hills(32);
        data.ObjectTypes = [new ScatterObjectType { Name = "rock", Prefabs = [Rock()] }];
        data.AddObject(0, 5, 6, 0, 1);
        Spawn(data, new Vector3(1, 2, 3));
        _h.Run(2);
        Assert.True(World.EntityCount > 5);
        Assert.Equal(before + 1, EntityScene.FromWorld(World).Prefab.Count);
    }

    [Fact]
    public void AConvertedNodeIsTheSameTerrain()
    {
        var root = new Node3D { Name = "Level" };
        root.AddChild(new Terrain3D { Name = "Ground", Data = Hills(32), Position = new Vector3(4, 0, 0), LodBias = 2f, MacroTextureResolution = 512 });
        var scene = NodeTwins.Convert(root, out var problems);
        Assert.Empty(problems);
        scene!.Spawn(World);
        _h.Run(1);
        var ground = Terrains.At(10, 10)!;
        Assert.Equal((new Vector3(4, 0, 0), 2f, 512), (ground.Position, ground.LodBias, ground.MacroTextureResolution));
    }

    [Fact]
    public void SteadyFramesAllocateNothing()
    {
        var data = Hills();
        data.FoliageTypes = [new FoliageType { Mesh = new BoxMesh(), Density = 0.5f, CullDistance = 30f, ThinBand = 10f }];
        Spawn(data);
        var eye = World.Spawn(new LocalTransform(new Vector3(10, 20, 10)), default(GlobalTransform), new CameraView());
        var frame = 0;
        void Frames()
        {
            for (var i = 0; i < 120; i++, frame++)
            {
                World.Get<LocalTransform>(eye).Translation = new Vector3(32 + 40 * MathF.Sin(frame * 0.05f), 25, 32 + 40 * MathF.Cos(frame * 0.05f));
                _h.Run(1);
            }
        }

        Frames();
        Assert.Equal(0, AllocationGate.SmallestWindow(Frames));
    }
}

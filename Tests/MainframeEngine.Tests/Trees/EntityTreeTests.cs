using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Physics;
using MainframeEngine.Trees;

namespace MainframeEngine.Tests.Trees;

/// <summary>Trees and forests of entities (docs/worlds/procedural-trees.md#trees-of-entities, ADR 0396). The meshes and levels are those of the nodes' tests: it is the same code.</summary>
[Collection(nameof(SerialAllocationGates))]
public sealed class EntityTreeTests : IDisposable
{
    private readonly PhysicsHarness3D _h = new();

    private World World => _h.Tree.World;

    public void Dispose() => _h.Dispose();

    private static TreeSpecies Bush() => new() { Preset = "Bush 2", Style = TreeStyle.LowPoly };

    private static TreeSpecies Aspen() => new() { Preset = "Aspen Small", Seeds = [1, 2] };

    private static TreePlacements Grove() => new([Aspen(), Bush()],
    [
        new TreePlacement(new Vector3(2, 0, 2), 0f, 1f, 0),
        new TreePlacement(new Vector3(8, 0, 2), 1f, 2f, 0),
        new TreePlacement(new Vector3(40, 0, 2), 0f, 1f, 1),
    ]);

    [Fact]
    public void ATreeHasALevelForEveryDistanceAndASolidTrunk()
    {
        var species = Aspen();
        var tree = World.Spawn(new LocalTransform(new Vector3(10, 1, 0)), new TreeInstance(ResourceHandle.Of(species), 1) { MaxDistance = 200f });
        _h.Run(1);

        var levels = World.TreeInstances.Of(tree);
        var mesh = species.GetVariant(1)!;
        Assert.Equal(3, levels.Length);
        for (var lod = 0; lod < 3; lod++)
        {
            Assert.Same(mesh.Lods[lod], World.Read<MeshInstance>(levels[lod]).Mesh.Value);
            Assert.Equal(mesh.Lods[0].Bounds, mesh.Lods[lod].Bounds); // so they switch together
            var look = Assert.IsType<SurfaceMaterials>(World.Read<MeshInstance>(levels[lod]).Material.Value);
            Assert.Same(species.ResolveBarkMaterial(mesh), look.Of(mesh.Lods[lod], 0));
            Assert.Same(species.ResolveLeafMaterial(mesh, lod), look.Of(mesh.Lods[lod], 1));
        }

        Assert.Equal([(0f, 30f), (30f, 75f), (75f, 200f)], levels.Select(it => (World.Read<VisibilityRange>(it).Begin, World.Read<VisibilityRange>(it).End)));
        Assert.True(_h.Query.RayCast(new Vector3(10, 2, 5), new Vector3(10, 2, -5), out var hit));
        Assert.Equal(levels[0], hit.Entity);
        Assert.Equal(mesh.TrunkRadius, hit.Position.Z, 2);

        ref var given = ref World.Get<TreeInstance>(tree);
        (given.Lod1Distance, given.Visible) = (50f, false);
        _h.Run(1);
        Assert.Equal(levels, World.TreeInstances.Of(tree)); // the same entities
        Assert.Equal((50f, false), (World.Read<VisibilityRange>(levels[1]).Begin, World.Read<MeshInstance>(levels[1]).Visible));

        species.Seeds = [1, 3];
        World.Get<TreeInstance>(tree).Collision = false;
        _h.Run(1);
        Assert.False(World.IsAlive(levels[0]));
        levels = World.TreeInstances.Of(tree);
        Assert.Same(species.GetVariant(1)!.Lods[0], World.Read<MeshInstance>(levels[0]).Mesh.Value);
        Assert.False(_h.Query.RayCast(new Vector3(10, 2, 5), new Vector3(10, 2, -5), out _));

        World.Despawn(tree);
        _h.Run(1);
        Assert.False(World.IsAlive(levels[0]));
    }

    [Fact]
    public void TreesOfAPresetShareTheirMeshes()
    {
        Entity Spawn() => World.Spawn(new LocalTransform(Vector3.Zero), new TreeInstance(ResourceHandle.Of(new TreeSpecies { Preset = "Bush 2", Style = TreeStyle.LowPoly, Seeds = [7] })));
        var (one, other) = (Spawn(), Spawn());
        _h.Run(1);
        Assert.Same(World.Read<MeshInstance>(World.TreeInstances.Of(one)[0]).Mesh.Value, World.Read<MeshInstance>(World.TreeInstances.Of(other)[0]).Mesh.Value);
    }

    [Fact]
    public void AForestIsBatchesAndTrunksInChunks()
    {
        var forest = World.Spawn(new LocalTransform(new Vector3(100, 0, 0)), new Forest(ResourceHandle.Of(Grove())));
        _h.Run(1);

        var (stand, batches, trunks) = World.Forests.Of(forest);
        Assert.Equal(2, stand.ChunkCount);
        Assert.Equal(stand.Batches.Count, batches.Length);
        Assert.Equal(3, stand.Batches.Where(static it => it.Lod == 0).Sum(static it => it.Trees.InstanceCount));
        Assert.Equal(new Vector3(100, 0, 0), World.Read<GlobalTransform>(batches[0]).Translation);
        Assert.False(World.Read<MultiMeshInstance>(batches[stand.Batches.FindIndex(static it => it.Lod == 2)]).CastsShadows); // ShadowMaxLod

        // The trunk of the second tree is twice as thick, and moved with the forest.
        Assert.True(_h.Query.RayCast(new Vector3(108, 1, 10), new Vector3(108, 1, -10), out var hit));
        Assert.Contains(hit.Entity, trunks);
        var radius = stand.Batches[0].Lod == 0 ? Aspen().GetVariant(TreePlacements.VariantOf(new Vector3(8, 0, 2), 2))!.TrunkRadius : 0f;
        Assert.Equal(2f + 2f * radius, hit.Position.Z, 2);

        // A distance is only a number; a new place for the trees builds it again.
        World.Get<Forest>(forest).Lod1Distance = 12f;
        _h.Run(1);
        Assert.Equal(batches, World.Forests.Of(forest).Batches);
        Assert.Equal(12f, stand.Batches[0].End);
        World.Get<Forest>(forest).Trees.Value!.Set([new TreePlacement(new Vector3(1, 0, 1), 0f, 1f, 1)]);
        _h.Run(1);
        Assert.All(batches, it => Assert.False(World.IsAlive(it)));
        Assert.Equal(1, World.Forests.Of(forest).Stand.ChunkCount);

        batches = World.Forests.Of(forest).Batches;
        World.Remove<Forest>(forest);
        _h.Run(1);
        Assert.All(batches, it => Assert.False(World.IsAlive(it)));
    }

    [Fact]
    public void AForestKeepsWhatALoadingThreadHasBuilt()
    {
        using var level = new World();
        var trees = new TreePlacements([Bush()], [new TreePlacement(new Vector3(1, 0, 1), 0.5f, 1.5f, 0)]);
        var wood = level.Spawn(new LocalTransform(Vector3.Zero), new Forest(ResourceHandle.Of(trees)) { Lod1Distance = 20f, ShadowMaxLod = 2 });
        var lonely = new TreeSpecies { Preset = "Bush 1", Seeds = [4], Style = TreeStyle.LowPoly };
        var alone = level.Spawn(new LocalTransform(Vector3.Zero), new TreeInstance(ResourceHandle.Of(lonely)) { CastsShadows = false });

        var scene = EntityScene.Parse(EntityScene.FromWorld(level, new Dictionary<string, Entity> { ["Wood"] = wood, ["Lone"] = alone }).ToJson(), "Level");
        TreeInstances.Prepare(scene.Prefab, TestContext.Current.CancellationToken);
        Forests.Prepare(scene.Prefab, TestContext.Current.CancellationToken);
        var there = scene.Spawn(World);
        var forest = World.Read<Forest>(there["Wood"]);
        Assert.Equal((20f, 2), (forest.Lod1Distance, forest.ShadowMaxLod));
        Assert.Equal(new TreePlacement(new Vector3(1, 0, 1), 0.5f, 1.5f, 0), forest.Trees.Value![0]);
        var stand = forest.Trees.Value.Prepared;
        Assert.NotNull(stand);
        _h.Run(1);
        Assert.Same(stand, World.Forests.Of(there["Wood"]).Stand);
        var lone = World.Read<TreeInstance>(there["Lone"]);
        Assert.Equal(("Bush 1", 4, false), (lone.Species.Value!.Preset, lone.Species.Value.Seeds[0], lone.CastsShadows));
        Assert.Equal(TreeStyle.LowPoly, lone.Species.Value.Style);
    }

    // What a loading thread makes for a tile that is not wanted any more when it is ready.
    [Fact]
    public void AForestThatNeverCameKeepsNoHandles()
    {
        using var level = new World();
        var trees = new TreePlacements([Bush()], [new TreePlacement(new Vector3(1, 0, 1), 0.5f, 1.5f, 0)]);
        level.Spawn(new LocalTransform(Vector3.Zero), new Forest(ResourceHandle.Of(trees)));
        Forests.Prepare(Prefab.Capture(level), TestContext.Current.CancellationToken);
        var stand = trees.Prepared!;
        var plants = stand.Batches.Select(static batch => ResourceHandle.Of(batch.Trees)).ToArray();
        var looks = stand.Batches.Select(static batch => ResourceHandle.Of<Material>(batch.Look)).ToArray();
        Assert.NotEmpty(plants);
        Assert.All(stand.Batches, static batch => Assert.NotNull(batch.Trees.Prepared));

        ResourceLoader.Unload(trees, withHandles: true);
        Assert.Null(trees.Prepared);
        Assert.All(plants, static handle => Assert.Null(handle.Value));
        Assert.All(looks, static handle => Assert.Null(handle.Value));
    }

    [Fact]
    public void SteadyFramesAllocateNothing()
    {
        World.Spawn(new LocalTransform(Vector3.Zero), new Forest(ResourceHandle.Of(Grove())) { ValueJitter = 0.1f });
        World.Spawn(new LocalTransform(Vector3.One), new TreeInstance(ResourceHandle.Of(Bush())));
        World.Spawn(new LocalTransform(Vector3.One), new Forest());
        World.Spawn(new LocalTransform(Vector3.One), new TreeInstance());
        _h.Run(60);
        Assert.Equal(0, AllocationGate.SmallestWindow(() => _h.Run(60)));
    }
}

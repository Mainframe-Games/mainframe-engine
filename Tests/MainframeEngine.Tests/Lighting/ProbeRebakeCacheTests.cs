using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Trees;

namespace MainframeEngine.Tests.Lighting;

/// <summary>
/// #485: a re-bake keeps the inputs of the entities, the proxies and the scene between captures
/// (<see cref="ProbeBakeSceneBuilder.SceneCache"/>). Its probes must be those of a capture that reads everything again,
/// bit for bit, after any change of the scene; and a capture in a large unchanged scene reads only what changed.
/// </summary>
public class ProbeRebakeCacheTests
{
    private static readonly ProbeGrid Grid = new(ProbeLayout.Box, new Vector3(-6f, 0.5f, -6f), new Vector3(2f), 7, 2, 7, []);

    private static readonly ProbeBakeSettings Settings = new() { RaysPerProbe = 48, BounceRays = 24, Bounces = 1 };

    private static void RebakeAll(LightProbeData probes, ProbeBakeScene scene)
    {
        var rebaker = new ProbeRebaker(probes) { ProbesPerFrame = 64 };
        Assert.Equal(Grid.ProbeCount, rebaker.Mark(new Aabb(new Vector3(-100f), new Vector3(100f))));
        rebaker.Begin(scene, Settings);
        for (var i = 0; i < 10_000 && !rebaker.IsIdle; i++)
        {
            rebaker.Frame();
            rebaker.WaitForBatch();
        }

        Assert.True(rebaker.IsIdle);
    }

    private static TreeSpecies Bush(params int[] seeds) => new() { Preset = "Bush 2", Style = TreeStyle.LowPoly, Seeds = seeds };

    private static TreePlacement[] Placements(int count, float spacing = 3f)
    {
        var side = (int)MathF.Ceiling(MathF.Sqrt(count));
        var placements = new TreePlacement[count];
        for (var i = 0; i < count; i++)
            placements[i] = new TreePlacement(new Vector3(-5f + i % side * spacing, 0f, -5f + i / side * spacing), i * 0.7f, 0.8f + 0.1f * (i % 3), i % 2);
        return placements;
    }

    private static MultiMesh Rows(Mesh mesh, int count)
    {
        var transforms = new Transform3D[count];
        for (var i = 0; i < count; i++)
            transforms[i] = Transform3D.FromTrs(new Vector3(i % 8 * 1.5f, 0.5f, i / 8 * 1.5f), Quaternion.Identity, Vector3.One);
        return new MultiMesh { Mesh = mesh, Transforms = transforms };
    }

    [Fact]
    public void ACachedCaptureRebakesTheProbesOfAFreshOneAfterEveryKindOfChange()
    {
        var cancel = TestContext.Current.CancellationToken;
        using var probes = new ProbeWorld();
        var world = probes.World;
        var data = TerrainData.Create(TerrainProfile.Realistic, 64, 1f, 16);
        data.SetHeightsFrom(static (x, z) => 0.3f * MathF.Sin(x * 0.3f) * MathF.Cos(z * 0.2f));
        probes.Terrain(data, new Vector3(-32f, 0f, -32f));
        var sun = world.Spawn(new LocalTransform(Vector3.Zero, Quaternion.CreateFromYawPitchRoll(0.5f, -0.9f, 0f)), new DirectionalLightSource());
        var props = world.Spawn(LocalTransform.Identity);
        var box = new BoxMesh { Size = new Vector3(1f, 2f, 1f) };
        for (var i = 0; i < 4; i++)
            world.Add(probes.Mesh(box, new Vector3(-4f + i * 3f, 1f, -4f)), new Parent(props));
        var rows = Rows(new BoxMesh { Size = new Vector3(0.5f, 1f, 0.5f) }, 16);
        var crops = world.Spawn(new LocalTransform(new Vector3(-5f, 0f, 2f)), new MultiMeshInstance(ResourceHandle.Of(rows)));
        // The last tree has no species yet.
        var placements = new TreePlacements([Bush(1, 2), Bush(3), null!], [.. Placements(9), new TreePlacement(new Vector3(2f, 0f, -2f), 0f, 1f, 2)]);
        var forest = world.Spawn(LocalTransform.Identity, new Forest(ResourceHandle.Of(placements)));
        var species = Bush(5, 6);
        var single = world.Spawn(new LocalTransform(new Vector3(4f, 0f, 4f)), new TreeInstance(ResourceHandle.Of(species)));

        var cache = new ProbeBakeSceneBuilder.SceneCache();
        var first = probes.Capture().Replay().Build();
        Assert.Equal(4 + 16 + 9 + 1, first.InstanceCount);
        var a = ProbeBaker.Bake(first, Grid, Settings, null, cancel).Data;
        var b = ProbeBaker.Bake(first, Grid, Settings, null, cancel).Data;
        Assert.True(a.Coefficients.SequenceEqual(b.Coefficients));

        // After each change: one re-bake from a capture with the cache, one from a capture that reads everything.
        void Check(string change, int read, int? instances = null)
        {
            var kept = probes.Capture(cache: cache).Build();
            var fresh = probes.Capture().Replay().Build();
            Assert.Equal(fresh.InstanceCount, kept.InstanceCount);
            Assert.True(read == cache.InputsRead, $"{change}: {cache.InputsRead} entities read, not {read}");
            if (instances is { } expected)
                Assert.Equal(expected, kept.InstanceCount);
            RebakeAll(a, kept);
            RebakeAll(b, fresh);
            Assert.True(a.Coefficients.SequenceEqual(b.Coefficients), change);
        }

        ref LocalTransform Place(Entity entity) => ref world.Get<LocalTransform>(entity);

        Check("the first capture", read: 4 + 1 + 1 + 1);
        var entities = cache.InputCount;
        // Nothing changed: the scene is the last one.
        var scene = probes.Capture(cache: cache).Build();
        Assert.Same(scene, probes.Capture(cache: cache).Build());
        Assert.Equal((0, 0, 1), (cache.InputsRead, cache.InstancesRead, cache.SceneBuilds));
        var (meshBuilds, treeBuilds) = (cache.MeshBuilds, cache.TreeBuilds);

        var tower = probes.Mesh(new BoxMesh { Size = new Vector3(2f, 4f, 2f) }, new Vector3(1f, 2f, 0f));
        Check("an entity added", read: 1, instances: 31);
        Assert.Equal((meshBuilds + 1, treeBuilds, entities + 1, 1), (cache.MeshBuilds, cache.TreeBuilds, cache.InputCount, cache.BranchBuilds));
        Place(tower).Translation = new Vector3(-1f, 2f, 1f);
        Check("an entity moved", read: 1);
        Assert.Equal(meshBuilds + 1, cache.MeshBuilds);
        world.Add(tower, new VisibilityRange(0f, 100f));
        Check("an entity in another place in memory", read: 0, instances: 31);
        world.Get<MeshInstance>(tower).Visible = false;
        Check("an entity hidden", read: 0, instances: 30);
        Assert.Equal(entities, cache.InputCount);
        world.Get<MeshInstance>(tower).Visible = true;
        Check("an entity shown", read: 1);
        var mesh = new BoxMesh { Size = new Vector3(3f, 3f, 3f) };
        world.Get<MeshInstance>(tower).Mesh = ResourceHandle.Of<Mesh>(mesh);
        Check("a mesh swapped", read: 1);
        mesh.Size = new Vector3(1f, 5f, 1f);
        Check("a mesh edited", read: 1);
        var red = new StandardMaterial3D { AlbedoColor = System.Drawing.Color.Red };
        world.Get<MeshInstance>(tower).Material = ResourceHandle.Of<Material>(red);
        Check("a material swapped", read: 1);
        red.AlbedoColor = System.Drawing.Color.White;
        Check("a material edited", read: 1);
        red.Transparency = AlphaMode.Blend;
        Check("a material made transparent", read: 1);
        world.Get<MeshInstance>(tower).Material = default;
        world.Get<MeshInstance>(tower).GIMode = GIMode.Dynamic;
        Check("an entity no longer static", read: 0, instances: 30);
        world.Get<MeshInstance>(tower).GIMode = GIMode.Static;
        Check("an entity static again", read: 1, instances: 31);
        world.Despawn(tower);
        Check("an entity gone", read: 0, instances: 30);
        Assert.Equal(entities, cache.InputCount);
        var next = probes.Mesh(mesh, new Vector3(-1f, 2f, 1f));
        Check("another in its place", read: 1, instances: 31);
        world.Despawn(next);

        box.Size = new Vector3(1.5f, 1f, 1.5f);
        Check("a shared mesh edited", read: 4);
        Place(props).Translation = new Vector3(0f, 0f, 1f);
        Check("a parent moved", read: 4);

        rows.SetInstanceTransform(3, Transform3D.FromTrs(new Vector3(4f, 1f, 1f), Quaternion.Identity, new Vector3(3f)));
        Check("a copy of a multimesh moved", read: 1);
        rows.VisibleInstanceCount = 5;
        Check("fewer copies drawn", read: 1, instances: 30 - 11);
        Place(crops).Translation = new Vector3(-4f, 0f, 3f);
        Check("a multimesh moved", read: 1);
        world.Get<MultiMeshInstance>(crops).Instances = ResourceHandle.Of(Rows(box, 6));
        Check("a multimesh swapped", read: 1, instances: 20);

        placements.Set(Placements(6));
        Check("the placements of a forest edited", read: 1, instances: 17);
        Assert.Equal(2, cache.BranchBuilds);
        placements.Species[1] = Bush(8);
        Check("a species of a forest replaced in place", read: 1);
        placements.Species[2] = Bush(4);
        Check("a missing species of a forest set in place", read: 1);
        placements.Species[0].Seeds = [1, 9];
        Check("the seeds of a species changed", read: 1);
        Place(forest).Translation = new Vector3(1f, 0f, 0f);
        Check("a forest moved", read: 1);
        Place(single).Translation = new Vector3(3f, 0f, 2f);
        Check("a tree moved", read: 1);
        species.Seeds = [7];
        Check("a tree grown from another seed", read: 1);
        world.Get<TreeInstance>(single).Visible = false;
        world.Get<Forest>(forest).Visible = false;
        Check("the trees hidden", read: 0, instances: 10);

        var builds = cache.Terrain.Builds;
        data.SetHeights(new Rect2I(30, 30, 3, 3), [2f, 2f, 2f, 2f, 3f, 2f, 2f, 2f, 2f]);
        Check("the terrain edited", read: 0);
        Assert.Equal(builds + 1, cache.Terrain.Builds);
        Place(sun).Rotation = Quaternion.CreateFromYawPitchRoll(2f, -0.5f, 0f);
        Check("the sun turned", read: 0);
        Assert.Equal(builds + 1, cache.Terrain.Builds);
    }

    // A scene whose instance counts scale with nothing but the two arguments: the entities stay the same.
    private static Entity AddLarge(ProbeWorld probes, int trees, int multimesh)
    {
        probes.World.Spawn(LocalTransform.Identity, new Forest(ResourceHandle.Of(new TreePlacements([Bush(1, 2), Bush(3)], Placements(trees, 8f)))));
        var crop = new BoxMesh { Size = new Vector3(0.5f, 1f, 0.5f) };
        for (var m = 0; m < 4; m++)
            probes.World.Spawn(new LocalTransform(new Vector3(m * 100f, 0f, 200f)), new MultiMeshInstance(ResourceHandle.Of(Rows(crop, multimesh))));
        var box = new BoxMesh { Size = new Vector3(1f, 2f, 1f) };
        Entity prop = default;
        for (var i = 0; i < 200; i++)
            prop = probes.Mesh(i % 2 == 0 ? box : new BoxMesh { Size = new Vector3(2f, 1f + i, 2f) }, new Vector3(i * 3f, 1f, -50f));
        return prop;
    }

    [Theory]
    [InlineData(500, 250)]
    [InlineData(4000, 2000)]
    public void ACaptureOfAnUnchangedSceneReadsNoInstanceWhateverTheirCount(int trees, int multimesh)
    {
        using var probes = new ProbeWorld();
        var prop = AddLarge(probes, trees, multimesh);
        var cache = new ProbeBakeSceneBuilder.SceneCache();
        var scene = probes.Capture(cache: cache).Build();
        Assert.Equal((205, trees + 4 * multimesh + 200), (cache.InputsRead, cache.InstancesRead));
        Assert.Equal(trees + 4 * multimesh + 200, scene.InstanceCount);
        Assert.Equal((102, 3, 1, 1), (cache.MeshBuilds, cache.TreeBuilds, cache.SceneBuilds, cache.BranchBuilds));

        // Nothing changed: no entity's inputs are read, and the main thread allocates the same few kilobytes (the list of
        // 205 inputs and the recorder) whether the scene has 1 700 instances or 12 200. Reading them all again takes a
        // megabyte of steps.
        ProbeBakeInputs? inputs = null;
        var bytes = AllocationGate.SmallestWindow(() => inputs = probes.Capture(cache: cache));
        Assert.Equal((0, 0), (cache.InputsRead, cache.InstancesRead));
        Assert.InRange(bytes, 1, 16 * 1024);
        Assert.Same(scene, inputs!.Build());

        // One prop moved: one entity and one instance are read; no proxy and no branch BVH is built again.
        probes.World.Get<LocalTransform>(prop).Translation.Z += 5f;
        var moved = probes.Capture(cache: cache).Build();
        Assert.NotSame(scene, moved);
        Assert.Same(scene.Branches, moved.Branches);
        Assert.Equal((1, 1), (cache.InputsRead, cache.InstancesRead));
        Assert.Equal((102, 3, 2, 1), (cache.MeshBuilds, cache.TreeBuilds, cache.SceneBuilds, cache.BranchBuilds));
    }

    [Fact]
    public void RepeatedInvalidatesKeepTheSceneAndReadOnlyTheNewBuilding()
    {
        using var probes = new ProbeWorld();
        AddLarge(probes, 64, 32);
        var volume = probes.Volume(new Vector3(0f, 2.5f, 0f), new Vector3(8f, 4f, 8f), new LightProbeBakeSettings { ProbeSpacing = new Vector3(2f), RaysPerProbe = 32, Bounces = 1 });
        probes.Bake(volume);
        var region = new Aabb(new Vector3(-1f, 0f, -1f), new Vector3(1f, 2f, 1f));
        for (var i = 0; i < 3; i++)
            probes.Rebake(volume, region);
        var baking = probes.Bakes.BakingOf(volume);
        var cache = baking.RebakeCache!;
        Assert.Equal(3, baking.Rebaker!.WorkSetsCompleted);
        Assert.Equal((0, 1, 1), (cache.InputsRead, cache.SceneBuilds, cache.BranchBuilds));
        var meshes = cache.MeshBuilds;
        probes.Mesh(new BoxMesh { Size = new Vector3(2f, 4f, 2f) }, new Vector3(0f, 2f, 0f));
        probes.Rebake(volume, region);
        Assert.Equal((1, 1, 2, 1, meshes + 1), (cache.InputsRead, cache.InstancesRead, cache.SceneBuilds, cache.BranchBuilds, cache.MeshBuilds));
    }
}

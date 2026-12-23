using System.Numerics;
using MainframeEngine.Trees;

namespace MainframeEngine.Tests.Lighting;

/// <summary>
/// #485: a re-bake keeps the nodes' inputs, the proxies and the scene between captures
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
        var tree = new SceneTree { EditMode = true };
        var root = new Node3D { Name = "Scene" };
        var data = TerrainData.Create(TerrainProfile.Realistic, 64, 1f, 16);
        data.SetHeightsFrom(static (x, z) => 0.3f * MathF.Sin(x * 0.3f) * MathF.Cos(z * 0.2f));
        var terrain = new Terrain3D { Name = "Terrain", Data = data, Position = new Vector3(-32f, 0f, -32f) };
        root.AddChild(terrain);
        var sun = new DirectionalLight3D { Name = "Sun", RotationDegrees = new Vector3(-50f, 30f, 0f) };
        root.AddChild(sun);
        var props = new Node3D { Name = "Props" };
        var box = new BoxMesh { Size = new Vector3(1f, 2f, 1f) };
        for (var i = 0; i < 4; i++)
            props.AddChild(new MeshInstance3D { Mesh = box, Position = new Vector3(-4f + i * 3f, 1f, -4f) });
        root.AddChild(props);
        var rows = Rows(new BoxMesh { Size = new Vector3(0.5f, 1f, 0.5f) }, 16);
        var crops = new MultiMeshInstance3D { Name = "Crops", Multimesh = rows, Position = new Vector3(-5f, 0f, 2f) };
        root.AddChild(crops);
        var forest = new TreeScatter { Name = "Forest", Species = [Bush(1, 2), Bush(3), null!] };
        forest.SetPlacements([.. Placements(9), new TreePlacement(new Vector3(2f, 0f, -2f), 0f, 1f, 2)]); // the last one has no species yet
        root.AddChild(forest);
        var single = new Tree3D { Name = "Tree", Preset = "Bush 2", Style = TreeStyle.LowPoly, Seed = 5, Position = new Vector3(4f, 0f, 4f) };
        root.AddChild(single);
        tree.Root.AddChild(root);

        var cache = new ProbeBakeSceneBuilder.SceneCache();
        var first = ProbeBakeSceneBuilder.Capture(root).Replay().Build();
        Assert.True(first.InstanceCount >= 4 + 16 + 9 + 1);
        var a = ProbeBaker.Bake(first, Grid, Settings, null, cancel).Data;
        var b = ProbeBaker.Bake(first, Grid, Settings, null, cancel).Data;
        Assert.True(a.Coefficients.SequenceEqual(b.Coefficients));

        // After each change: one re-bake from a capture with the cache, one from a capture that reads everything.
        void Check(string change, int? nodesRead = null)
        {
            var kept = ProbeBakeSceneBuilder.Capture(root, cache: cache).Build();
            var fresh = ProbeBakeSceneBuilder.Capture(root).Replay().Build();
            Assert.Equal(fresh.InstanceCount, kept.InstanceCount);
            if (nodesRead is { } expected)
                Assert.True(expected == cache.NodesRead, $"{change}: {cache.NodesRead} nodes read, not {expected}");
            RebakeAll(a, kept);
            RebakeAll(b, fresh);
            Assert.True(a.Coefficients.SequenceEqual(b.Coefficients), change);
        }

        Check("the first capture", nodesRead: 4 + 1 + 1 + 1);
        var nodes = cache.NodeCount;
        // Nothing changed: the scene is the last one.
        var scene = ProbeBakeSceneBuilder.Capture(root, cache: cache).Build();
        Assert.Same(scene, ProbeBakeSceneBuilder.Capture(root, cache: cache).Build());
        Assert.Equal((0, 0, 1), (cache.NodesRead, cache.InstancesRead, cache.SceneBuilds));
        var (meshBuilds, treeBuilds) = (cache.MeshBuilds, cache.TreeBuilds);

        var tower = new MeshInstance3D { Name = "Tower", Mesh = new BoxMesh { Size = new Vector3(2f, 4f, 2f) }, Position = new Vector3(1f, 2f, 0f) };
        root.AddChild(tower);
        Check("a node added", nodesRead: 1);
        Assert.Equal((meshBuilds + 1, treeBuilds, nodes + 1, 1), (cache.MeshBuilds, cache.TreeBuilds, cache.NodeCount, cache.BranchBuilds));
        tower.Position = new Vector3(-1f, 2f, 1f);
        Check("a node moved", nodesRead: 1);
        Assert.Equal(meshBuilds + 1, cache.MeshBuilds);
        tower.Visible = false;
        Check("a node hidden", nodesRead: 0);
        Assert.Equal(nodes, cache.NodeCount);
        tower.Visible = true;
        Check("a node shown", nodesRead: 1);
        tower.Mesh = new BoxMesh { Size = new Vector3(3f, 3f, 3f) };
        Check("a mesh swapped", nodesRead: 1);
        ((BoxMesh)tower.Mesh).Size = new Vector3(1f, 5f, 1f);
        Check("a mesh edited", nodesRead: 1);
        var red = new StandardMaterial3D { AlbedoColor = System.Drawing.Color.Red };
        tower.MaterialOverride = red;
        Check("a material swapped", nodesRead: 1);
        red.AlbedoColor = System.Drawing.Color.White;
        Check("a material edited", nodesRead: 1);
        red.Transparency = AlphaMode.Blend;
        Check("a material made transparent", nodesRead: 1);
        tower.MaterialOverride = null;
        tower.GIMode = GIMode.Dynamic;
        Check("a node no longer static", nodesRead: 0);
        tower.GIMode = GIMode.Static;
        Check("a node static again", nodesRead: 1);
        root.RemoveChild(tower);
        Check("a node removed", nodesRead: 0);
        Assert.Equal(nodes, cache.NodeCount);

        box.Size = new Vector3(1.5f, 1f, 1.5f);
        Check("a shared mesh edited", nodesRead: 4);
        props.Position = new Vector3(0f, 0f, 1f);
        Check("a parent moved", nodesRead: 4);
        props.Visible = false;
        Check("a parent hidden", nodesRead: 0);
        props.Visible = true;
        Check("a parent shown", nodesRead: 4);

        rows.SetInstanceTransform(3, Transform3D.FromTrs(new Vector3(4f, 1f, 1f), Quaternion.Identity, new Vector3(3f)));
        Check("a multimesh instance moved", nodesRead: 1);
        rows.VisibleInstanceCount = 5;
        Check("fewer multimesh instances drawn", nodesRead: 1);
        crops.Position = new Vector3(-4f, 0f, 3f);
        Check("a multimesh node moved", nodesRead: 1);
        crops.Multimesh = Rows(box, 6);
        Check("a multimesh swapped", nodesRead: 1);

        forest.SetPlacements(Placements(6));
        Check("a scatter's placements edited", nodesRead: 1);
        Assert.Equal(2, cache.BranchBuilds);
        forest.Species[1] = Bush(8);
        Check("a scatter's species replaced in place", nodesRead: 1);
        forest.Species[2] = Bush(4);
        Check("a scatter's missing species set in place", nodesRead: 1);
        forest.Species[0].Seeds = [1, 9];
        Check("a species' seeds changed", nodesRead: 1);
        forest.Position = new Vector3(1f, 0f, 0f);
        Check("a scatter moved", nodesRead: 1);
        single.Position = new Vector3(3f, 0f, 2f);
        Check("a tree moved", nodesRead: 1);
        single.Seed = 6;
        Check("a tree regenerated");

        var builds = cache.Terrain.Builds;
        data.SetHeights(new Rect2I(30, 30, 3, 3), [2f, 2f, 2f, 2f, 3f, 2f, 2f, 2f, 2f]);
        Check("the terrain edited", nodesRead: 0);
        Assert.Equal(builds + 1, cache.Terrain.Builds);
        sun.RotationDegrees = new Vector3(-30f, 120f, 0f);
        Check("the sun turned", nodesRead: 0);
        Assert.Equal(builds + 1, cache.Terrain.Builds);
        tree.Shutdown();
    }

    // A scene whose instance counts scale with nothing but the two arguments: the nodes stay the same.
    private static (SceneTree Tree, Node3D Root, MeshInstance3D Prop) Large(int scatter, int multimesh)
    {
        var tree = new SceneTree { EditMode = true };
        var root = new Node3D { Name = "Scene" };
        var forest = new TreeScatter { Name = "Forest", Species = [Bush(1, 2), Bush(3)] };
        forest.SetPlacements(Placements(scatter, 8f));
        root.AddChild(forest);
        var crop = new BoxMesh { Size = new Vector3(0.5f, 1f, 0.5f) };
        for (var m = 0; m < 4; m++)
            root.AddChild(new MultiMeshInstance3D { Multimesh = Rows(crop, multimesh), Position = new Vector3(m * 100f, 0f, 200f) });
        var box = new BoxMesh { Size = new Vector3(1f, 2f, 1f) };
        MeshInstance3D prop = null!;
        for (var i = 0; i < 200; i++)
            root.AddChild(prop = new MeshInstance3D { Mesh = i % 2 == 0 ? box : new BoxMesh { Size = new Vector3(2f, 1f + i, 2f) }, Position = new Vector3(i * 3f, 1f, -50f) });
        tree.Root.AddChild(root);
        return (tree, root, prop);
    }

    [Theory]
    [InlineData(500, 250)]
    [InlineData(4000, 2000)]
    public void ACaptureOfAnUnchangedSceneReadsNoInstanceWhateverTheirCount(int scatter, int multimesh)
    {
        var (tree, root, prop) = Large(scatter, multimesh);
        var cache = new ProbeBakeSceneBuilder.SceneCache();
        var scene = ProbeBakeSceneBuilder.Capture(root, cache: cache).Build();
        Assert.Equal((205, scatter + 4 * multimesh + 200), (cache.NodesRead, cache.InstancesRead));
        Assert.Equal(scatter + 4 * multimesh + 200, scene.InstanceCount);
        Assert.Equal((102, 3, 1, 1), (cache.MeshBuilds, cache.TreeBuilds, cache.SceneBuilds, cache.BranchBuilds));

        // Nothing changed: no node's inputs are read, and the main thread allocates the same few kilobytes (the list of
        // 205 inputs and the recorder) whether the scene has 1 700 instances or 12 200. Reading them all again takes a
        // megabyte of steps.
        ProbeBakeInputs? inputs = null;
        var bytes = AllocationGate.SmallestWindow(() => inputs = ProbeBakeSceneBuilder.Capture(root, cache: cache));
        Assert.Equal((0, 0), (cache.NodesRead, cache.InstancesRead));
        Assert.InRange(bytes, 1, 16 * 1024);
        Assert.Same(scene, inputs!.Build());

        // One prop moved: one node and one instance are read; no proxy and no branch BVH is built again.
        prop.Position += new Vector3(0f, 0f, 5f);
        var moved = ProbeBakeSceneBuilder.Capture(root, cache: cache).Build();
        Assert.NotSame(scene, moved);
        Assert.Same(scene.Branches, moved.Branches);
        Assert.Equal((1, 1), (cache.NodesRead, cache.InstancesRead));
        Assert.Equal((102, 3, 2, 1), (cache.MeshBuilds, cache.TreeBuilds, cache.SceneBuilds, cache.BranchBuilds));
        tree.Shutdown();
    }

    [Fact]
    public void RepeatedInvalidatesKeepTheSceneAndReadOnlyTheNewBuilding()
    {
        var (tree, root, _) = Large(64, 32);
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

        for (var i = 0; i < 3; i++)
            Rebake();
        var cache = volume.RebakeCache!;
        Assert.Equal(3, volume.Rebaker!.WorkSetsCompleted);
        Assert.Equal((0, 1, 1), (cache.NodesRead, cache.SceneBuilds, cache.BranchBuilds));
        var meshes = cache.MeshBuilds;
        root.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(2f, 4f, 2f) }, Position = new Vector3(0f, 2f, 0f) });
        Rebake();
        Assert.Equal((1, 1, 2, 1, meshes + 1), (cache.NodesRead, cache.InstancesRead, cache.SceneBuilds, cache.BranchBuilds, cache.MeshBuilds));
        tree.Shutdown();
    }
}

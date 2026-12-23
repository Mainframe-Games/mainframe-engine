using System.Numerics;

namespace MainframeEngine.Tests.Rendering.Meshes;

/// <summary>#361: the render world follows the tree, and nodes report what the renderer has to read again.</summary>
public sealed class RenderWorldTests
{
    private static SceneTree Tree() => new(new ServerRegistry());

    private static List<GeometryInstance3D> Order(World3D world)
    {
        var nodes = new List<GeometryInstance3D>();
        foreach (var chunk in world.RenderWorld.Instances)
            foreach (var instance in chunk.ReadColumn<RenderInstance>())
                nodes.Add(world.RenderWorld.NodeAt(instance.Node));
        return nodes;
    }

    private static void Read(World3D world)
    {
        world.RenderWorld.TakeDirty();
        world.RenderWorld.FinishDirty();
    }

    [Fact]
    public void InstancesKeepTheOrderOfTheNodeList()
    {
        var tree = Tree();
        var world = tree.Root.World3D;
        var random = new Random(1);
        var nodes = new List<MeshInstance3D>();
        for (var i = 0; i < 400; i++)
        {
            if (nodes.Count > 0 && random.Next(3) == 0)
            {
                var gone = nodes[random.Next(nodes.Count)];
                nodes.Remove(gone);
                tree.Root.RemoveChild(gone);
                gone.Dispose();
            }
            else
            {
                var node = new MeshInstance3D { Name = $"N{i}" };
                nodes.Add(node);
                tree.Root.AddChild(node);
            }

            if (i == 200)
                Read(world);
        }

        Assert.Equal(world.Geometry, Order(world));
        Assert.Equal(nodes.Count, world.RenderWorld.Count);
    }

    [Fact]
    public void EveryPropertyTheRendererReadsMarksTheNode()
    {
        var tree = Tree();
        var world = tree.Root.World3D;
        var parent = new Node3D { Name = "Parent" };
        var node = new MeshInstance3D { Name = "Node" };
        parent.AddChild(node);
        tree.Root.AddChild(parent);
        Assert.Equal(1, world.RenderWorld.DirtyCount);

        Action[] changes =
        [
            () => node.Position = Vector3.One,
            () => parent.Position = Vector3.One,
            () => node.Visible = false,
            () => parent.Visible = false,
            () => node.Mesh = new BoxMesh(),
            () => node.MaterialOverride = new StandardMaterial3D(),
            () => node.MaterialOverlay = new StandardMaterial3D(),
            () => node.CastShadows = false,
            () => node.ShadowCasterLod = ShadowCasterLod.Fine,
            () => node.LodBias = 2f,
            () => node.VisibilityRangeBegin = 1f,
            () => node.VisibilityRangeEnd = 2f,
            () => node.VisibilityRangeBeginMargin = 1f,
            () => node.VisibilityRangeEndMargin = 1f,
            () => node.VisibilityRangeFadeMode = VisibilityRangeFadeMode.Self,
            () => node.CustomAabb = new Aabb(-Vector3.One, Vector3.One),
        ];
        for (var i = 0; i < changes.Length; i++)
        {
            Read(world);
            _ = node.ModelMatrix; // as the renderer does: a transform reports again only once it was read
            Assert.Equal(0, world.RenderWorld.DirtyCount);
            changes[i]();
            changes[i]();
            Assert.True(world.RenderWorld.DirtyCount == 1, $"change {i} left {world.RenderWorld.DirtyCount} nodes to read");
        }
    }

    [Fact]
    public void NodesThatLeaveWhileChangedAreForgotten()
    {
        var tree = Tree();
        var world = tree.Root.World3D;
        var nodes = Enumerable.Range(0, 5).Select(i => new MeshInstance3D { Name = $"N{i}" }).ToArray();
        foreach (var node in nodes)
            tree.Root.AddChild(node);

        tree.Root.RemoveChild(nodes[1]);
        tree.Root.RemoveChild(nodes[4]);
        nodes[1].LodBias = 3f; // outside the tree: nothing to report to
        Assert.Equal([nodes[0], nodes[3], nodes[2]], world.RenderWorld.TakeDirty());
        world.RenderWorld.FinishDirty();

        tree.Root.AddChild(nodes[1]);
        nodes[0].LodBias = 3f;
        Assert.Equal([nodes[1], nodes[0]], world.RenderWorld.TakeDirty());
        world.RenderWorld.FinishDirty();
        nodes[4].Dispose();
    }

    // An instance of 2 m at a position, or one that is wider than a cell.
    private static MeshInstance3D Put(RenderWorld world, MeshInstance3D? node, Vector3 position, float size = 2f)
    {
        if (node is null)
        {
            node = new MeshInstance3D();
            world.Add(node);
        }

        var half = new Vector3(size / 2f);
        world.Write(node, Matrix4x4.CreateTranslation(position), new Aabb(position - half, position + half), default, 1, moves: false);
        return node;
    }

    private static List<List<GeometryInstance3D>> Chunks(RenderWorld world)
    {
        var chunks = new List<List<GeometryInstance3D>>();
        for (var c = 0; c < world.Rows.Chunks; c++)
            chunks.Add([.. world.Rows.InstancesOf(c).ToArray().Select(i => world.NodeAt(i.Node))]);
        return chunks;
    }

    private static bool Together(RenderWorld world, GeometryInstance3D a, GeometryInstance3D b) => Chunks(world).Single(c => c.Contains(a)).Contains(b);

    [Fact]
    public void InstancesShareChunksWithTheirNeighbours()
    {
        var world = new RenderWorld();
        var here = Put(world, null, new Vector3(10f, 0f, 10f));
        var near = Put(world, null, new Vector3(400f, 50f, 300f));
        var behind = Put(world, null, new Vector3(-10f, 0f, 10f));
        var wide = Put(world, null, new Vector3(10f, 0f, 10f), size: 65f);
        world.MoveToAreas();
        Assert.True(Together(world, here, near));
        Assert.False(Together(world, here, behind));
        Assert.False(Together(world, here, wide));

        // Past the border by less than 8 m it stays, further it goes.
        Put(world, near, new Vector3(518f, 0f, 300f));
        world.MoveToAreas();
        Assert.True(Together(world, here, near));
        Put(world, near, new Vector3(522f, 0f, 300f));
        world.MoveToAreas();
        Assert.False(Together(world, here, near));
        world.Remove(near);
        world.MoveToAreas();
        Assert.Equal(3, Chunks(world).Sum(c => c.Count));
    }

    [Fact]
    public void ACrowdedAreaSplits()
    {
        var world = new RenderWorld();
        var nodes = new List<MeshInstance3D>();
        var random = new Random(441);
        for (var i = 0; i < RenderWorld.SplitRows + 200; i++)
        {
            nodes.Add(Put(world, null, new Vector3(random.NextSingle() * 512f, 0f, random.NextSingle() * 512f)));
            if (i == RenderWorld.SplitRows - 1)
            {
                world.MoveToAreas();
                Assert.Contains(Chunks(world), c => c.Max(n => Position(world, n).X) - c.Min(n => Position(world, n).X) > 300f);
            }
        }

        world.MoveToAreas();
        var chunks = Chunks(world);
        Assert.Equal(nodes.Count, chunks.Sum(c => c.Count));
        foreach (var chunk in chunks)
        {
            var cells = chunk.Select(n => Position(world, n)).Select(p => (MathF.Floor(p.X / RenderWorld.Cell), MathF.Floor(p.Z / RenderWorld.Cell))).Distinct();
            Assert.Single(cells);
        }

        foreach (var node in nodes)
            world.Remove(node);
        Assert.Equal(0, world.Count);
        Assert.Empty(Chunks(world));
    }

    private static Vector3 Position(RenderWorld world, GeometryInstance3D node)
    {
        for (var c = 0; c < world.Rows.Chunks; c++)
            for (var i = 0; i < world.Rows.InstancesOf(c).Length; i++)
                if (world.Rows.InstancesOf(c)[i].ObjectId == node.ObjectId)
                    return world.Rows.BoundsOf(c)[i].World.Center;
        throw new InvalidOperationException("The node has no row.");
    }
}

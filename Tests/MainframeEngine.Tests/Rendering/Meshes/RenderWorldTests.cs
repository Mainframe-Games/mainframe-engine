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
}

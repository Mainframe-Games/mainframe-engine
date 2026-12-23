using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Scene;

internal struct Drift
{
    public Vector3 Velocity;
}

internal static partial class SceneSystems
{
    [System(Schedule.FixedUpdate)]
    private static void Move(ref LocalTransform transform, in Drift drift, Res<ScheduleTime> time) =>
        transform.Translation += drift.Velocity * time.Value.Delta;
}

/// <summary>Nodes and their entities, and schedules run by the tree (docs/engine/transforms.md#nodes).</summary>
public sealed class SceneTreeEcsTests
{
    private static readonly GameTime Frame = new() { DeltaTime = 1f / 60f, FrameCount = 1 };

    [Fact]
    public void EveryNode3DInTheTreeHasAnEntityOnceTheWorldIsUsed()
    {
        var tree = new SceneTree();
        var parent = new Node3D { Position = new Vector3(1, 0, 0) };
        var child = new Node3D { Position = new Vector3(0, 1, 0) };
        parent.AddChild(child);
        Assert.True(child.Entity.IsNull); // not in a tree
        tree.Root.AddChild(parent);

        var later = new Node3D();
        _ = tree.World;
        child.AddChild(later);

        Assert.Equal(parent.Entity, tree.World.Read<Parent>(child.Entity).Value);
        Assert.Equal(child.Entity, tree.World.Read<Parent>(later.Entity).Value);
        Assert.False(tree.World.Has<Parent>(parent.Entity));
        Assert.Same(child, tree.NodeOf(child.Entity));
        Assert.Null(tree.NodeOf(tree.World.Spawn()));

        var entity = later.Entity;
        later.Free();
        Assert.False(tree.World.IsAlive(entity));
        Assert.Null(tree.NodeOf(entity));
        child.Reparent(tree.Root);
        Assert.False(tree.World.Has<Parent>(child.Entity));
        tree.Shutdown();
    }

    [Fact]
    public void ANodeUnderAPlainNodeHasNoParentEntity()
    {
        var tree = new SceneTree();
        var top = new Node3D();
        var plain = new Node();
        var below = new Node3D();
        plain.AddChild(below);
        top.AddChild(plain);
        tree.Root.AddChild(top);

        Assert.False(tree.World.Has<Parent>(below.Entity));
        tree.Shutdown();
    }

    [Fact]
    public void TheGlobalTransformOfAnEntityIsExactlyItsNodes()
    {
        var random = new Random(5);
        var tree = new SceneTree();
        var nodes = new List<Node3D>();
        for (var i = 0; i < 300; i++)
        {
            var node = new Node3D();
            (i > 0 && i % 5 != 0 ? (Node)nodes[random.Next(Math.Max(0, i - 20), i)] : tree.Root).AddChild(node);
            nodes.Add(node);
        }

        _ = tree.World;
        for (var frame = 0; frame < 10; frame++)
        {
            for (var i = 0; i < 30; i++)
            {
                var node = nodes[random.Next(nodes.Count)];
                node.Position = new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle());
                node.RotationDegrees = new Vector3(random.Next(360), random.Next(360), random.Next(360));
                node.Scale = new Vector3(0.9f + (random.NextSingle() * 0.2f));
            }

            tree.Tick(Frame);
            foreach (var node in nodes)
                Assert.Equal(GlobalTransform.From(node.GlobalTransform), tree.World.Read<GlobalTransform>(node.Entity));
        }

        tree.Shutdown();
    }

    [Fact]
    public void ASystemMovesANodeAndWhatHangsFromIt()
    {
        var tree = new SceneTree();
        SceneSystems.AddSystems(tree.Schedules);
        var parent = new Node3D { RotationDegrees = new Vector3(0, 90, 0) };
        var child = new NotifyingNode3D { Position = Vector3.UnitY };
        parent.AddChild(child);
        tree.Root.AddChild(parent);
        tree.World.Add(parent.Entity, new Drift { Velocity = new Vector3(60, 0, 0) });
        var rider = tree.World.Spawn(new LocalTransform(Vector3.UnitZ), default(GlobalTransform), new Parent(child.Entity));
        tree.Tick(Frame);
        var notified = child.Notifications;

        tree.Tick(Frame);

        Assert.Equal(2f, parent.Position.X, 1e-4f);
        Assert.Equal(2f, child.GlobalPosition.X, 1e-4f);
        Assert.Equal(90f, parent.RotationDegrees.Y, 1e-3f);
        Assert.Equal(notified + 1, child.Notifications);
        Assert.True(Vector3.Distance(new Vector3(3, 1, 0), tree.World.Read<GlobalTransform>(rider).Translation) < 1e-4f);

        // Set on the node: the system goes on from there.
        parent.Position = new Vector3(10, 0, 0);
        tree.Tick(Frame);
        Assert.Equal(11f, parent.Position.X, 1e-4f);

        tree.Paused = true;
        tree.Tick(Frame);
        Assert.Equal(11f, parent.Position.X, 1e-4f);
        tree.Shutdown();
    }

    [Fact]
    public void NodesAreRelativeToTheOriginCell()
    {
        var tree = new SceneTree();
        var parent = new Node3D { Position = new Vector3(100, 0, 0) };
        var child = new Node3D { Position = Vector3.UnitY };
        parent.AddChild(child);
        tree.Root.AddChild(parent);
        var world = tree.World;
        tree.Tick(Frame);
        Assert.Equal(new Vector3(100, 0, 0), parent.Position); // nodes do not change cells by themselves
        Assert.Equal(default, world.Read<WorldCell>(parent.Entity));

        var far = new WorldCell(800, 0, 0);
        parent.GetWorld3D()!.OriginCell = far;
        tree.Tick(Frame);
        Assert.Equal(new Vector3(100, 0, 0), parent.Position);
        Assert.Equal(far, world.Read<WorldCell>(child.Entity));
        Assert.Equal(new WorldPosition(new WorldCell(802, 0, 0), new Vector3(-28, 1, 0)), child.GlobalWorldPosition);

        child.GlobalWorldPosition = new WorldPosition(new WorldCell(801, 0, 0), new Vector3(1, 2, 3));
        Assert.Equal(new Vector3(65, 2, 3), child.GlobalPosition);

        var late = new Node3D();
        tree.Root.AddChild(late);
        Assert.Equal(far, world.Read<WorldCell>(late.Entity));
        tree.Shutdown();
    }

    [Fact]
    public void ANode2DHasAnEntityToo()
    {
        var tree = new SceneTree();
        var parent = new Node2D { Position = new Vector2(10, 0), Rotation = 0.5f, SkewDegrees = 10f };
        var child = new Node2D { Position = new Vector2(0, 5) };
        parent.AddChild(child);
        tree.Root.AddChild(parent);
        Assert.Same(child, tree.NodeOf(child.Entity));
        tree.Tick(Frame);
        Assert.Equal(child.GlobalTransform, tree.World.Read<GlobalTransform2D>(child.Entity).Value);

        tree.World.Get<LocalTransform2D>(parent.Entity).Translation = new Vector2(20, 1);
        tree.Tick(Frame);
        Assert.Equal(new Vector2(20, 1), parent.Position);
        Assert.Equal(child.GlobalTransform, tree.World.Read<GlobalTransform2D>(child.Entity).Value);

        child.TopLevel = true;
        tree.Tick(Frame);
        Assert.False(tree.World.Has<Parent>(child.Entity));
        Assert.Equal(new Vector2(0, 5), tree.World.Read<GlobalTransform2D>(child.Entity).Value.Origin);

        child.TopLevel = false;
        child.Position = new Vector2(1, 1);
        tree.Tick(Frame);
        Assert.Equal(child.GlobalTransform, tree.World.Read<GlobalTransform2D>(child.Entity).Value);
        parent.Free();
        Assert.Equal(0, tree.World.EntityCount);
        tree.Shutdown();
    }

    [Fact]
    public void WhenBothAreWrittenTheNodeCounts()
    {
        var tree = new SceneTree();
        var node = new Node3D();
        tree.Root.AddChild(node);
        tree.Tick(Frame);

        tree.World.Get<LocalTransform>(node.Entity).Translation = Vector3.UnitX;
        tree.Tick(Frame);
        Assert.Equal(Vector3.UnitX, node.Position);

        tree.World.Get<LocalTransform>(node.Entity).Translation = Vector3.UnitY;
        node.Position = Vector3.UnitZ;
        tree.Tick(Frame);
        Assert.Equal(Vector3.UnitZ, node.Position);
        Assert.Equal(Vector3.UnitZ, tree.World.Read<GlobalTransform>(node.Entity).Translation);
        tree.Shutdown();
    }

    [Fact]
    public void AnEntityDespawnedByGameCodeLeavesItsNodeAlone()
    {
        var tree = new SceneTree();
        var node = new Node3D();
        tree.Root.AddChild(node);
        tree.World.Despawn(node.Entity);
        node.Position = Vector3.UnitX;

        tree.Tick(Frame);

        Assert.Equal(Vector3.UnitX, node.GlobalPosition);
        node.Free();
        tree.Shutdown();
    }

    [Fact]
    public void ASteadyFrameWithSystemsAllocatesNothing()
    {
        var tree = new SceneTree();
        SceneSystems.AddSystems(tree.Schedules);
        for (var i = 0; i < 500; i++)
        {
            var node = new SpinnerNode3D();
            node.AddChild(new NotifyingNode3D());
            tree.Root.AddChild(node);
            if (i % 2 == 0)
                tree.World.Add(node.Entity, new Drift { Velocity = Vector3.One });
        }

        for (var i = 0; i < 30; i++)
            tree.Tick(Frame);

        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            for (var i = 0; i < 60; i++)
                tree.Tick(Frame);
        }));
        tree.Shutdown();
    }
}

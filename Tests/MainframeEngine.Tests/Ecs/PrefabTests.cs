using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Ecs;

/// <summary>Capturing prefabs and spawning copies of them (docs/engine/ecs.md#prefabs).</summary>
public class PrefabTests
{
    private struct Aim : IEntityReferences
    {
        public float Angle;
        public Entity Target;
        public Entity Owner;

        public void VisitEntities(EntityVisitor visitor)
        {
            visitor.Visit(ref Target);
            visitor.Visit(ref Owner);
        }
    }

    private struct Number
    {
        public int Value;
    }

    private struct Marked : ITag;

    private struct Wrong : IEntityReferences
    {
        public Entity Target { get; set; }

        public readonly void VisitEntities(EntityVisitor visitor)
        {
            var copy = Target;
            visitor.Visit(ref copy);
        }
    }

    [Fact]
    public void ACopyHasTheSameComponentsAndRefersToItself()
    {
        using var source = new World();
        var outside = source.Spawn();
        var tank = Tank(source, outside, out var turret);
        var prefab = Prefab.Capture(source, tank);
        Assert.Equal(3, prefab.Count);
        Assert.True(prefab.HasRoot);

        using var world = new World();
        world.Spawn(new Number { Value = 5 }); // so that indices differ
        for (var i = 0; i < 3; i++)
        {
            var copy = world.Spawn(prefab);
            Assert.False(world.Has<Parent>(copy));
            Assert.Equal(new Vector3(1, 2, 3), world.Read<LocalTransform>(copy).Translation);
            world.PropagateTransforms();
            var copiedTurret = Assert.Single(world.Hierarchy.ChildrenOf(copy).ToArray());
            var barrel = Assert.Single(world.Hierarchy.ChildrenOf(copiedTurret).ToArray());
            Assert.True(world.Has<Marked>(copiedTurret));
            var aim = world.Read<Aim>(copiedTurret);
            Assert.Equal((0.5f, barrel, Entity.Null), (aim.Angle, aim.Target, aim.Owner)); // the owner was not captured
            Assert.Equal(new Vector3(1, 3, 4), world.Read<GlobalTransform>(barrel).Translation);
            Assert.Equal(1 + ((i + 1) * 3), world.EntityCount);
        }

        // The prefab is on its own: neither world changes it.
        source.Get<Aim>(turret).Angle = 9f;
        Assert.Equal(0.5f, FirstAim(world));
        source.Dispose();
        world.Spawn(prefab);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(2500)] // many chunks, small and large
    public void ManyCopiesAreEachWhole(int copies)
    {
        using var source = new World();
        var prefab = Prefab.Capture(source, Tank(source, default, out _));
        using var world = new World();
        for (var i = 0; i < 100; i++) // freed indices are taken first, and chunks have rows already
            world.Spawn(new LocalTransform(Vector3.One), default(GlobalTransform), new Number());
        for (var i = 0; i < 50; i++)
            world.Despawn(First(world));

        var places = new LocalTransform[copies];
        for (var i = 0; i < copies; i++)
            places[i] = new LocalTransform(new Vector3(i, 0, 0));
        var roots = new Entity[copies];
        world.Spawn(prefab, places, roots);

        Assert.Equal(50 + (copies * 3), world.EntityCount);
        Assert.Equal(copies * 3, All(world).Distinct().Count() - 50);
        world.PropagateTransforms();
        for (var i = 0; i < copies; i++)
        {
            Assert.Equal(7, world.Read<Number>(roots[i]).Value);
            var turret = Assert.Single(world.Hierarchy.ChildrenOf(roots[i]).ToArray());
            var barrel = Assert.Single(world.Hierarchy.ChildrenOf(turret).ToArray());
            Assert.Equal(barrel, world.Read<Aim>(turret).Target);
            Assert.Equal(new Vector3(i, 1, 1), world.Read<GlobalTransform>(barrel).Translation);
        }

        foreach (var root in roots)
            world.Hierarchy.Despawn(root);
        Assert.Equal(50, world.EntityCount);
    }

    [Fact]
    public void AWholeWorldCanBeSpawnedInAnotherCell()
    {
        using var source = new World();
        for (var i = 0; i < 1000; i++)
            source.Spawn(new LocalTransform(new Vector3(i % 30, 0, 0)), default(GlobalTransform), new WorldCell(i % 2, 0, 0));
        var prefab = Prefab.Capture(source);
        Assert.False(prefab.HasRoot);

        using var world = new World();
        Assert.True(world.Spawn(prefab, new WorldCell(100, 0, -5)).IsNull);
        var count = 0;
        foreach (var chunk in world.Query<WorldCell, LocalTransform>())
        {
            foreach (var cell in chunk.ReadColumn<WorldCell>())
                Assert.Equal(new WorldCell(100 + (count++ % 2), 0, -5), cell);
        }

        Assert.Equal(1000, count);
        Assert.Throws<ArgumentException>(() => world.Spawn(prefab, LocalTransform.Identity));
    }

    [Fact]
    public void CommandsSpawnPrefabs()
    {
        using var world = new World();
        var prefab = Prefab.Capture(world, Tank(world, default, out _));
        var commands = world.GetCommands();
        var root = commands.Spawn(prefab, new LocalTransform(new Vector3(4, 0, 0)));
        commands.Add(root, default(Marked));
        var dropped = commands.Spawn(prefab, LocalTransform.Identity);
        commands.Despawn(dropped);
        Assert.False(world.IsAlive(root));

        world.ApplyCommands();
        Assert.True(world.Has<Marked>(root));
        Assert.Equal(new Vector3(4, 0, 0), world.Read<LocalTransform>(root).Translation);
        world.Hierarchy.Update();
        Assert.Equal(1, world.Hierarchy.ChildrenOf(root).Length);
        Assert.False(world.IsAlive(dropped));

        var count = world.EntityCount;
        commands.Spawn(prefab, LocalTransform.Identity);
        commands.Clear();
        world.ApplyCommands();
        Assert.Equal(count, world.EntityCount);
    }

    [Fact]
    public void APrefabOnTheCanvasIsPlacedThere()
    {
        using var world = new World();
        var coin = world.Spawn(LocalTransform2D.Identity, default(Marked));
        world.Spawn(LocalTransform2D.Identity, new Parent(coin));
        var prefab = Prefab.Capture(world, coin);
        var commands = world.GetCommands();
        commands.Spawn(prefab, new LocalTransform2D(new Vector2(1, 2)));
        commands.Clear(); // steps over the place
        var root = commands.Spawn(prefab, new LocalTransform2D(new Vector2(3, 4)));
        var last = commands.Spawn(new LocalTransform2D(new Vector2(5, 6)));

        world.ApplyCommands();
        Assert.Equal(new Vector2(3, 4), world.Read<LocalTransform2D>(root).Translation);
        Assert.Equal(new Vector2(5, 6), world.Read<LocalTransform2D>(last).Translation);
        Assert.Equal(new Vector2(7, 8), world.Read<LocalTransform2D>(world.Spawn(prefab, new LocalTransform2D(new Vector2(7, 8)))).Translation);
        world.Hierarchy.Update();
        Assert.Equal(1, world.Hierarchy.ChildrenOf(root).Length);
        Assert.Throws<ArgumentException>(() => world.Spawn(prefab, LocalTransform.Identity));
    }

    [Fact]
    public void ANodesEntityIsCapturedWithoutTheNode()
    {
        var tree = new SceneTree();
        var node = new Node3D { Position = new Vector3(1, 0, 0) };
        node.AddChild(new Node3D());
        tree.Root.AddChild(node);
        var prefab = Prefab.Capture(tree.World, node.Entity);
        var copy = tree.World.Spawn(prefab, new LocalTransform(new Vector3(5, 0, 0)));
        tree.Tick(new GameTime() { DeltaTime = 1f / 60f, FrameCount = 1 });
        Assert.Null(tree.NodeOf(copy));
        Assert.Same(node, tree.NodeOf(node.Entity));
        Assert.Equal(new Vector3(1, 0, 0), node.Position);
        tree.Shutdown();
    }

    [Fact]
    public void DespawningAQueryTakesWhatItMatches()
    {
        using var world = new World();
        var kept = new List<Entity>();
        for (var i = 0; i < 5000; i++)
        {
            var entity = world.Spawn(new Number { Value = i });
            if (i % 2 == 0)
                world.Add(entity, default(Marked));
            else
                kept.Add(entity);
        }

        world.Despawn(world.Query<Marked>());

        Assert.Equal(2500, world.EntityCount);
        Assert.True(world.Query<Marked>().IsEmpty);
        for (var i = 0; i < kept.Count; i++)
            Assert.Equal((i * 2) + 1, world.Read<Number>(kept[i]).Value);
        var again = world.Spawn(new Number { Value = -1 }, default(Marked));
        Assert.Equal(-1, world.Read<Number>(again).Value);
    }

    [Fact]
    public void NamingACopyOfAFieldIsAnError() => Assert.ThrowsAny<Exception>(() => EntityVisitor.OffsetsIn<Wrong>());

    [Fact]
    public void SpawningAllocatesNothing()
    {
        using var source = new World();
        var prefab = Prefab.Capture(source, Tank(source, default, out _));
        using var world = new World();
        var places = new LocalTransform[500];
        Array.Fill(places, LocalTransform.Identity);
        var roots = new Entity[places.Length];
        Frame();
        Assert.Equal(0, AllocationGate.SmallestWindow(Frame));

        void Frame()
        {
            world.Spawn(prefab, places, roots);
            foreach (var root in roots)
                world.Hierarchy.Despawn(root);
        }
    }

    /// <summary>A tank with a turret on it and a barrel on that.</summary>
    private static Entity Tank(World world, Entity owner, out Entity turret)
    {
        var tank = world.Spawn(new LocalTransform(new Vector3(1, 2, 3)), default(GlobalTransform), new Number { Value = 7 }, new Parent(owner));
        turret = world.Spawn(new LocalTransform(Vector3.UnitY), default(GlobalTransform), new Parent(tank), default(Marked));
        var barrel = world.Spawn(new LocalTransform(Vector3.UnitZ), default(GlobalTransform), new Parent(turret));
        world.Add(turret, new Aim { Angle = 0.5f, Target = barrel, Owner = owner });
        return tank;
    }

    private static float FirstAim(World world)
    {
        foreach (var chunk in world.Query<Aim>())
            return chunk.ReadColumn<Aim>()[0].Angle;
        return float.NaN;
    }

    private static Entity First(World world) => All(world)[0];

    private static List<Entity> All(World world)
    {
        var all = new List<Entity>();
        foreach (var chunk in world.QueryBuilder().Build())
            all.AddRange(chunk.Entities);
        return all;
    }
}

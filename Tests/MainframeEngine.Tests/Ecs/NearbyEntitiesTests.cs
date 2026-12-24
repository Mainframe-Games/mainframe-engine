using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Ecs;

/// <summary>What is near a place (docs/engine/nearby-entities.md): every query against a look at each entity in turn.</summary>
public class NearbyEntitiesTests
{
    [Theory]
    [InlineData(300, 60f, 8f)] // fewer entities than cells in most queries
    [InlineData(5_000, 60f, 4f)]
    [InlineData(20_000, 100f, 8f)] // sorted on the job workers
    [InlineData(20_000, 5_000f, 0.5f)] // sparse, and rows that share buckets
    [InlineData(9_000, 3f, 8f)] // all in a few cells
    public void QueriesFindWhatALookAtEachEntityFinds(int count, float extent, float cellSize)
    {
        using var world = new World();
        var random = new Random(7);
        var entities = Scatter(world, random, count, extent);
        var nearby = new NearbyEntities { CellSize = cellSize };
        nearby.Rebuild(world);
        Assert.Equal(count, nearby.Count);
        Span<NearbyEntity> nearest = new NearbyEntity[12];
        for (var i = 0; i < 60; i++)
        {
            var center = Point(random, extent * 1.1f);
            var radius = random.NextSingle() * extent * (i % 3 == 0 ? 1f : 0.1f);
            var layers = i % 4 == 0 ? 2u : uint.MaxValue;
            var inRadius = Sorted(entities.Where(e => (e.Layers & layers) != 0 && Squared(e.Position - center) <= radius * radius).Select(e => e.Entity));
            Assert.Equal(inRadius, Sorted(All(nearby.FindInRadius(center, radius, layers))));

            var (min, max) = (center - new Vector3(radius, radius * 0.5f, radius * 2f), center + new Vector3(radius));
            var inBox = Sorted(entities.Where(e => (e.Layers & layers) != 0 && Vector3.Clamp(e.Position, min, max) == e.Position).Select(e => e.Entity));
            Assert.Equal(inBox, Sorted(All(nearby.FindInBox(min, max, layers))));

            var except = entities[i].Entity;
            var byDistance = entities.Where(e => (e.Layers & layers) != 0 && e.Entity != except && Squared(e.Position - center) <= radius * radius)
                .OrderBy(e => Squared(e.Position - center)).ThenBy(e => e.Entity.Bits).Take(nearest.Length).Select(e => e.Entity).ToArray();
            var found = nearby.FindNearest(center, radius, nearest, layers, except);
            Assert.Equal(byDistance, nearest[..found].ToArray().Select(n => n.Entity));
            Assert.Equal(byDistance.Length > 0, nearby.TryFindNearest(center, radius, out var one, layers, except));
            Assert.Equal(byDistance.FirstOrDefault(), one.Entity);
        }
    }

    [Fact]
    public void QueriesOnTheCanvasFindWhatALookAtEachEntityFinds()
    {
        using var world = new World();
        var random = new Random(3);
        var entities = new List<(Entity Entity, Vector2 Position)>();
        for (var i = 0; i < 10_000; i++)
        {
            var at = new Vector2(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f) * 4_000f;
            entities.Add((world.Spawn(new LocalTransform2D(at), new Findable()), at));
        }

        var nearby = new NearbyEntities2D();
        nearby.Rebuild(world);
        var nearest = new NearbyEntity2D[5];
        for (var i = 0; i < 40; i++)
        {
            var center = new Vector2(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f) * 4_400f;
            var radius = random.NextSingle() * 300f;
            var hits = new List<Entity>();
            foreach (var hit in nearby.FindInRadius(center, radius))
                hits.Add(hit.Entity);
            Assert.Equal(Sorted(entities.Where(e => (e.Position - center).LengthSquared() <= radius * radius).Select(e => e.Entity)), Sorted(hits));
            hits.Clear();
            foreach (var hit in nearby.FindInRect(center, center + new Vector2(radius, 50f)))
                hits.Add(hit.Entity);
            Assert.Equal(Sorted(entities.Where(e => Vector2.Clamp(e.Position, center, center + new Vector2(radius, 50f)) == e.Position).Select(e => e.Entity)), Sorted(hits));
            var found = nearby.FindNearest(center, 500f, nearest);
            Assert.Equal(entities.Where(e => (e.Position - center).LengthSquared() <= 250_000f).OrderBy(e => (e.Position - center).LengthSquared()).Take(5).Select(e => e.Entity),
                nearest[..found].Select(n => n.Entity));
        }
    }

    [Fact]
    public void TheOrderIsTheSameOnAnyNumberOfWorkers()
    {
        using var world = new World();
        Scatter(world, new Random(11), 30_000, 80f);
        Entity[]? first = null;
        foreach (var workers in new[] { 0, 1, 7 })
        {
            using var jobs = new JobScheduler(workers, "Test job worker");
            var nearby = new NearbyEntities();
            nearby.Rebuild(world, default, jobs);
            var order = All(nearby.FindInBox(new Vector3(-40f), new Vector3(40f)));
            first ??= order;
            Assert.Equal(first, order);
        }
    }

    [Fact]
    public void OddQueriesFindNothingAndStop()
    {
        using var world = new World();
        var nearby = new NearbyEntities();
        nearby.Rebuild(world);
        Assert.Empty(All(nearby.FindInRadius(default, 1e9f)));
        Assert.False(nearby.TryFindNearest(default, float.PositiveInfinity, out _));

        var far = world.Spawn(new LocalTransform(new Vector3(1e12f, -3f, 0f)), new Findable());
        world.Spawn(new LocalTransform(new Vector3(float.NaN)), new Findable());
        var here = world.Spawn(new LocalTransform(new Vector3(-0.001f, 0f, 0f)), new Findable());
        nearby.Rebuild(world);
        Assert.Equal([here], All(nearby.FindInRadius(default, 0.001f)));
        Assert.Empty(All(nearby.FindInRadius(default, -1f)));
        Assert.Empty(All(nearby.FindInRadius(new Vector3(float.NaN), 5f)));
        Assert.Empty(All(nearby.FindInBox(new Vector3(1f), new Vector3(-1f))));
        Assert.Equal([far, here], All(nearby.FindInBox(new Vector3(float.NegativeInfinity), new Vector3(float.PositiveInfinity))).OrderBy(e => e.Index));
        Assert.True(nearby.TryFindNearest(default, float.PositiveInfinity, out var found, except: here));
        Assert.Equal(far, found.Entity);
        Assert.Equal(0, nearby.FindNearest(default, 5f, []));
        Assert.Throws<ArgumentOutOfRangeException>(() => nearby.CellSize = 0f);
    }

    [Fact]
    public void CellsOfTheWorldAndParentsCount()
    {
        using var world = new World();
        var car = world.Spawn(new LocalTransform(new Vector3(10f, 0f, 0f)), new WorldCell(1000, 0, 0), new Findable(2));
        var driver = world.Spawn(new LocalTransform(new Vector3(0f, 1f, 0f)), new WorldCell(1000, 0, 0), new Parent(car), new Findable(4));
        var nearby = new NearbyEntities();
        nearby.Rebuild(world, new WorldCell(999, 0, 0));
        Assert.True(nearby.TryFindNearest(new Vector3(74f, 0f, 0f), 0.5f, out var found));
        Assert.Equal(car, found.Entity);
        Assert.Equal(new Vector3(74f, 0f, 0f), found.Position);
        Assert.True(nearby.TryFindNearest(new Vector3(74f, 0f, 0f), 2f, out found, layers: 4));
        Assert.Equal((driver, 1f), (found.Entity, found.DistanceSquared));
    }

    /// <summary>In the scene tree: a system of each step sees where things were when it began, and what was despawned is gone in the next.</summary>
    [Fact]
    public void SystemsOfAStepAskWhatIsNear()
    {
        var tree = new SceneTree();
        LookSystems.AddSystems(tree.Schedules);
        var guard = tree.World.Spawn(new LocalTransform(Vector3.Zero), new Findable(1), new LookingGuard());
        var near = tree.World.Spawn(new LocalTransform(new Vector3(3f, 0f, 0f)), new Findable(2));
        var far = tree.World.Spawn(new LocalTransform(new Vector3(6f, 0f, 0f)), new Findable(2));
        var step = new GameTime { DeltaTime = 1f / 60f };
        tree.Tick(step);
        Assert.Equal((near, 2), (tree.World.Get<LookingGuard>(guard).Target, tree.World.Get<LookingGuard>(guard).Seen));
        tree.World.Despawn(near);
        tree.Tick(step);
        Assert.Equal((far, 1), (tree.World.Get<LookingGuard>(guard).Target, tree.World.Get<LookingGuard>(guard).Seen));
        tree.Shutdown();
    }

    [Fact]
    public void BuildingAndAskingAllocateNothing()
    {
        using var world = new World();
        Scatter(world, new Random(5), 20_000, 60f);
        using var jobs = new JobScheduler(2, "Test job worker");
        var nearby = new NearbyEntities();
        var seen = 0;
        void Round()
        {
            nearby.Rebuild(world, default, jobs);
            Span<NearbyEntity> nearest = stackalloc NearbyEntity[8];
            seen += nearby.FindNearest(new Vector3(1f), 20f, nearest);
            foreach (var hit in nearby.FindInRadius(new Vector3(2f), 10f))
                seen += hit.Entity.Index & 1;
        }

        for (var i = 0; i < 20; i++)
            Round();
        Assert.Equal(0, AllocationGate.SmallestWindow(Round));
        Assert.NotEqual(0, seen);
    }

    private static List<(Entity Entity, Vector3 Position, uint Layers)> Scatter(World world, Random random, int count, float extent)
    {
        var entities = new List<(Entity, Vector3, uint)>(count);
        for (var i = 0; i < count; i++)
        {
            var at = Point(random, extent);
            var layers = i % 5 == 0 ? 3u : 1u;
            entities.Add((world.Spawn(new LocalTransform(at), new Findable(layers)), at, layers));
        }

        return entities;
    }

    private static Vector3 Point(Random random, float extent) =>
        new Vector3(random.NextSingle() - 0.5f, (random.NextSingle() - 0.5f) * 0.2f, random.NextSingle() - 0.5f) * extent;

    private static float Squared(Vector3 v) => (v.X * v.X) + (v.Y * v.Y) + (v.Z * v.Z);

    private static Entity[] Sorted(IEnumerable<Entity> entities) => [.. entities.OrderBy(e => e.Bits)];

    private static Entity[] All(NearbyEntities.Found found)
    {
        var all = new List<Entity>();
        foreach (var hit in found)
            all.Add(hit.Entity);
        return [.. all];
    }
}

internal struct LookingGuard
{
    public Entity Target;
    public int Seen;
}

internal static partial class LookSystems
{
    [System(Schedule.FixedUpdate)]
    private static void Look(Entity self, ref LookingGuard guard, in LocalTransform transform, Res<NearbyEntities> nearby)
    {
        guard.Target = nearby.Value.TryFindNearest(transform.Translation, 10f, out var found, except: self) ? found.Entity : Entity.Null;
        guard.Seen = 0;
        foreach (var hit in nearby.Value.FindInRadius(transform.Translation, 10f, layers: 2))
            guard.Seen += hit.DistanceSquared > 0f ? 1 : 0;
    }
}

using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Rendering.Meshes;

/// <summary>#361, #441: the render world keeps the instances that are near each other together.</summary>
public sealed class RenderWorldTests
{
    // An instance of 2 m at a position, or one that is wider than a cell.
    private static Entity Put(RenderWorld world, Entity instance, Vector3 position, float size = 2f)
    {
        if (instance.IsNull)
            instance = world.Add(world.Count, 0);
        var half = new Vector3(size / 2f);
        if (world.Write(instance, Matrix4x4.CreateTranslation(position), new Aabb(position - half, position + half), default, 1, moves: false))
            world.AddStrays([instance]);
        return instance;
    }

    private static List<List<Vector3>> Chunks(RenderWorld world)
    {
        var chunks = new List<List<Vector3>>();
        for (var c = 0; c < world.Rows.Chunks; c++)
            chunks.Add([.. world.Rows.BoundsOf(c).ToArray().Select(it => it.World.Center)]);
        return chunks;
    }

    // Slots are those of Put: the count when it was added.
    private static int ChunkOf(RenderWorld world, Entity instance)
    {
        var slot = world.Instance(instance).Slot;
        return Enumerable.Range(0, world.Rows.Chunks).Single(c => world.Rows.InstancesOf(c).ToArray().Any(it => it.Slot == slot));
    }

    private static bool Together(RenderWorld world, Entity a, Entity b) => ChunkOf(world, a) == ChunkOf(world, b);

    [Fact]
    public void InstancesShareChunksWithTheirNeighbours()
    {
        var world = new RenderWorld();
        var here = Put(world, default, new Vector3(10f, 0f, 10f));
        var near = Put(world, default, new Vector3(400f, 50f, 300f));
        var behind = Put(world, default, new Vector3(-10f, 0f, 10f));
        var wide = Put(world, default, new Vector3(10f, 0f, 10f), size: 65f);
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
        var instances = new List<Entity>();
        var random = new Random(441);
        for (var i = 0; i < RenderWorld.SplitRows + 200; i++)
        {
            instances.Add(Put(world, default, new Vector3(random.NextSingle() * 512f, 0f, random.NextSingle() * 512f)));
            if (i == RenderWorld.SplitRows - 1)
            {
                world.MoveToAreas();
                Assert.Contains(Chunks(world), c => c.Max(at => at.X) - c.Min(at => at.X) > 300f);
            }
        }

        world.MoveToAreas();
        var chunks = Chunks(world);
        Assert.Equal(instances.Count, chunks.Sum(c => c.Count));
        foreach (var chunk in chunks)
        {
            var cells = chunk.Select(p => (MathF.Floor(p.X / RenderWorld.Cell), MathF.Floor(p.Z / RenderWorld.Cell))).Distinct();
            Assert.Single(cells);
        }

        foreach (var instance in instances)
            world.Remove(instance);
        Assert.Equal(0, world.Count);
        Assert.Empty(Chunks(world));
    }
}

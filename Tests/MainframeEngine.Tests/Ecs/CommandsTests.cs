using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Ecs;

/// <summary>
/// Command buffers and change ticks (issue #357, docs/engine/ecs.md): commands apply in order at the sync point,
/// spawns hand out their handle at once, structural changes wait for the loop to end, and a column's tick moves only
/// when it is written or its rows change.
/// </summary>
public sealed class CommandsTests
{
    private struct Position
    {
        public Vector3 Value;
    }

    private struct Health
    {
        public int Value;
    }

    private struct Parent
    {
        public Entity Value;
    }

    private struct Dead : ITag;

    [Fact]
    public void NothingHappensUntilTheBufferIsApplied()
    {
        using var world = new World();
        var existing = world.Spawn(new Health { Value = 1 });
        var commands = world.GetCommands();
        Assert.Same(commands, world.GetCommands());

        var spawned = commands.Spawn(new Health { Value = 2 }, new Position { Value = Vector3.One });
        commands.Add(existing, new Position { Value = Vector3.UnitX });
        commands.Add<Dead>(existing);
        commands.Remove<Health>(existing);

        Assert.Equal(4, commands.Count);
        Assert.Equal(1, world.EntityCount);
        Assert.False(world.IsAlive(spawned));
        Assert.False(world.Has<Position>(existing));

        world.ApplyCommands();

        Assert.True(commands.IsEmpty);
        Assert.Equal(2, world.EntityCount);
        Assert.Equal(2, world.Get<Health>(spawned).Value);
        Assert.Equal(Vector3.One, world.Get<Position>(spawned).Value);
        Assert.Equal(Vector3.UnitX, world.Get<Position>(existing).Value);
        Assert.True(world.Has<Dead>(existing));
        Assert.False(world.Has<Health>(existing));
    }

    [Fact]
    public void CommandsApplyInTheOrderRecorded()
    {
        using var world = new World();
        var entity = world.Spawn();
        var commands = world.GetCommands();

        commands.Add(entity, new Health { Value = 1 });
        commands.Add(entity, new Health { Value = 2 });
        commands.Remove<Health>(entity);
        commands.Add(entity, new Health { Value = 3 });
        var shortLived = commands.Spawn(new Health { Value = 9 });
        commands.Despawn(shortLived);
        var late = commands.Spawn();
        commands.Add(late, new Health { Value = 4 });
        world.ApplyCommands();

        Assert.Equal(3, world.Get<Health>(entity).Value);
        Assert.False(world.IsAlive(shortLived));
        Assert.Equal(4, world.Get<Health>(late).Value);
        Assert.Equal(2, world.EntityCount);
    }

    [Fact]
    public void ASpawnedHandleCanBeStoredBeforeItIsAlive()
    {
        using var world = new World();
        var commands = world.GetCommands();
        var parent = commands.Spawn(new Health { Value = 10 });
        var child = commands.Spawn(new Parent { Value = parent });
        Assert.NotEqual(parent, child);
        world.ApplyCommands();

        Assert.Equal(parent, world.Get<Parent>(child).Value);
        Assert.Equal(10, world.Get<Health>(world.Get<Parent>(child).Value).Value);
    }

    [Fact]
    public void CommandsOnDeadEntitiesDoNothing()
    {
        using var world = new World();
        var entity = world.Spawn(new Health { Value = 1 });
        var commands = world.GetCommands();
        commands.Despawn(entity);
        commands.Despawn(entity);
        commands.Add(entity, new Position());
        commands.Remove<Health>(entity);
        var kept = commands.Spawn(new Health { Value = 2 });
        commands.Remove<Position>(kept);
        world.ApplyCommands();

        Assert.False(world.IsAlive(entity));
        Assert.Equal(1, world.EntityCount);
        Assert.Equal(2, world.Get<Health>(kept).Value);
    }

    [Fact]
    public void RecordingWorksDuringIterationAndApplyingWaitsForItsEnd()
    {
        using var world = new World();
        for (var i = 0; i < 5000; i++)
            world.Spawn(new Health { Value = i % 2 });
        var commands = world.GetCommands();

        foreach (var chunk in world.Query<Health>())
        {
            var healths = chunk.ReadColumn<Health>();
            var entities = chunk.Entities;
            var first = entities[0];
            for (var i = 0; i < chunk.Count; i++)
            {
                if (healths[i].Value == 0)
                    commands.Despawn(entities[i]);
                else
                    commands.Add<Dead>(entities[i]);
            }

            // The loop's chunk did not move: the same rows are still there.
            Assert.Equal(first, chunk.Entities[0]);
            Assert.Throws<InvalidOperationException>(world.ApplyCommands);
            Assert.Throws<InvalidOperationException>(commands.Apply);
        }

        Assert.Equal(5000, commands.Count);
        world.ApplyCommands();
        Assert.Equal(2500, world.EntityCount);
        Assert.Equal(2500, world.Query<Health, Dead>().EntityCount);
    }

    [Fact]
    public void BuffersApplyByThreadIndexThenOrder()
    {
        using var world = new World();
        var entity = world.Spawn(new Health { Value = 0 });
        world.GetCommands(2).Add(entity, new Health { Value = 3 });
        world.GetCommands(0).Add(entity, new Health { Value = 1 });
        world.GetCommands(1).Add(entity, new Health { Value = 2 });
        world.ApplyCommands();
        Assert.Equal(3, world.Get<Health>(entity).Value);

        // A buffer of its own is applied only by itself.
        var own = world.CreateCommands();
        own.Add(entity, new Health { Value = 7 });
        world.ApplyCommands();
        Assert.Equal(3, world.Get<Health>(entity).Value);
        own.Apply();
        Assert.Equal(7, world.Get<Health>(entity).Value);
    }

    [Fact]
    public void ClearDropsTheCommandsAndReleasesTheirEntities()
    {
        using var world = new World();
        var commands = world.GetCommands();
        var dropped = commands.Spawn(new Health { Value = 1 }, default(Dead));
        commands.Add(dropped, new Position());
        commands.Clear();
        world.ApplyCommands();

        Assert.True(commands.IsEmpty);
        Assert.Equal(0, world.EntityCount);
        Assert.False(world.IsAlive(dropped));

        // The index is free again, under a new generation.
        var next = world.Spawn();
        Assert.Equal(dropped.Index, next.Index);
        Assert.NotEqual(dropped.Generation, next.Generation);
    }

    [Fact]
    public void SpawnsRecordedOnManyThreadsGetDistinctEntities()
    {
        using var world = new World();
        const int threads = 8;
        const int perThread = 5000;
        for (var t = 0; t < threads; t++)
            world.GetCommands(t);

        Parallel.For(0, threads, t =>
        {
            var commands = world.GetCommands(t);
            for (var i = 0; i < perThread; i++)
                commands.Spawn(new Health { Value = (t * perThread) + i });
        });
        world.ApplyCommands();

        Assert.Equal(threads * perThread, world.EntityCount);
        var seen = new HashSet<int>();
        foreach (var chunk in world.Query<Health>())
        {
            for (var row = 0; row < chunk.Count; row++)
            {
                Assert.True(world.IsAlive(chunk.Entities[row]));
                Assert.True(seen.Add(chunk.ReadColumn<Health>()[row].Value));
            }
        }

        Assert.Equal(threads * perThread, seen.Count);
    }

    [Fact]
    public void ARepeatedComponentIsRefusedWhenRecorded()
    {
        using var world = new World();
        var commands = world.GetCommands();
        Assert.Throws<ArgumentException>(() => commands.Spawn(new Health(), new Health()));
        Assert.True(commands.IsEmpty);
    }

    [Fact]
    public void OnlyWritesMoveAColumnsTick()
    {
        using var world = new World();
        var entity = world.Spawn(new Health { Value = 1 }, new Position());
        var query = world.Query<Health, Position>();
        var lastRun = world.ChangeTick;
        world.AdvanceChangeTick();

        // Reading changes nothing.
        _ = world.Read<Health>(entity).Value;
        world.TryGet<Health>(entity, out _);
        foreach (var chunk in query)
        {
            _ = chunk.ReadColumn<Health>();
            Assert.False(chunk.HasChanged<Health>(lastRun));
            Assert.False(chunk.HasChanged<Position>(lastRun));
            Assert.True(chunk.HasChanged<Health>(0));
        }

        // Writing one column marks that column only.
        world.Get<Health>(entity).Value = 2;
        foreach (var chunk in query)
        {
            Assert.True(chunk.HasChanged<Health>(lastRun));
            Assert.False(chunk.HasChanged<Position>(lastRun));
            Assert.Equal(world.ChangeTick, chunk.ChangeTick<Health>());
        }

        lastRun = world.ChangeTick;
        world.AdvanceChangeTick();
        foreach (var chunk in query)
        {
            Assert.False(chunk.HasChanged<Health>(lastRun));
            _ = chunk.Column<Position>();
            Assert.True(chunk.HasChanged<Position>(lastRun));
        }

        lastRun = world.ChangeTick;
        world.AdvanceChangeTick();
        world.Set(entity, new Health { Value = 3 });
        world.Add(entity, new Position { Value = Vector3.One });
        foreach (var chunk in query)
        {
            Assert.True(chunk.HasChanged<Health>(lastRun));
            Assert.True(chunk.HasChanged<Position>(lastRun));
        }
    }

    [Fact]
    public void RowsArrivingOrMovingMarkTheChunk()
    {
        using var world = new World();
        var first = world.Spawn(new Health { Value = 1 });
        var second = world.Spawn(new Health { Value = 2 });
        var query = world.Query<Health>();

        var lastRun = world.ChangeTick;
        world.AdvanceChangeTick();
        world.Spawn(new Health { Value = 3 });
        foreach (var chunk in query)
            Assert.True(chunk.HasChanged<Health>(lastRun));

        // Despawning the first row moves the last row into it.
        lastRun = world.ChangeTick;
        world.AdvanceChangeTick();
        world.Despawn(first);
        foreach (var chunk in query)
            Assert.True(chunk.HasChanged<Health>(lastRun));

        // A command's write is stamped when it is applied.
        lastRun = world.ChangeTick;
        world.AdvanceChangeTick();
        world.GetCommands().Add(second, new Health { Value = 5 });
        foreach (var chunk in query)
            Assert.False(chunk.HasChanged<Health>(lastRun));
        world.ApplyCommands();
        foreach (var chunk in query)
            Assert.True(chunk.HasChanged<Health>(lastRun));
    }

    [Fact]
    public void UnchangedChunksCanBeSkipped()
    {
        using var world = new World();
        var entities = new List<Entity>();
        for (var i = 0; i < 10_000; i++)
            entities.Add(world.Spawn(new Health { Value = i }));
        var query = world.Query<Health>();
        Assert.True(query.ChunkCount > 4);

        var lastRun = world.ChangeTick;
        world.AdvanceChangeTick();
        world.Get<Health>(entities[^1]).Value = -1;

        var changed = 0;
        foreach (var chunk in query)
        {
            if (chunk.HasChanged<Health>(lastRun))
                changed++;
        }

        Assert.Equal(1, changed);
    }

    [Fact]
    public void RecordingAndApplyingAllocateNothingOnceWarm()
    {
        using var world = new World();
        var entities = new Entity[4000];
        for (var i = 0; i < entities.Length; i++)
            entities[i] = world.Spawn(new Health { Value = i });
        var commands = world.GetCommands();

        void Frame()
        {
            foreach (var chunk in world.Query<Health>())
            {
                var all = chunk.Entities;
                for (var i = 0; i < chunk.Count; i += 2)
                    commands.Add(all[i], new Position { Value = Vector3.One });
            }

            for (var i = 0; i < entities.Length; i += 4)
            {
                commands.Despawn(entities[i]);
                entities[i] = commands.Spawn(new Health { Value = i });
            }

            world.ApplyCommands();
            foreach (var chunk in world.Query<Health, Position>())
            {
                var all = chunk.Entities;
                for (var i = 0; i < chunk.Count; i++)
                    commands.Remove<Position>(all[i]);
            }

            world.ApplyCommands();
            world.AdvanceChangeTick();
        }

        Frame();
        Frame();
        Assert.Equal(0, AllocationGate.SmallestWindow(Frame));
        Assert.Equal(entities.Length, world.EntityCount);
    }

    [Fact]
    public void ChangesOfStructureAndCommandsAreCounted()
    {
        using var world = new World();
        var entity = world.Spawn(new Health());
        world.Set(entity, new Health { Value = 2 }); // moves nothing
        world.Add(entity, new Position());
        world.Remove<Position>(entity);
        Assert.Equal((3, 0), (world.StructuralChanges, world.CommandsApplied));

        var commands = world.GetCommands();
        commands.Spawn(new Health());
        commands.Add<Dead>(entity);
        commands.Add<Dead>(entity); // has it by then
        Assert.Equal((3, 0), (world.StructuralChanges, world.CommandsApplied));
        world.ApplyCommands();
        Assert.Equal((5, 3), (world.StructuralChanges, world.CommandsApplied));

        world.Despawn(world.Query<Health>());
        Assert.Equal(7, world.StructuralChanges);
    }
}

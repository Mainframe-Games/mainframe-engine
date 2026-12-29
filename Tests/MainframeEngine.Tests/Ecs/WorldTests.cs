using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Ecs;

/// <summary>
/// The ECS storage core (issue #356, docs/engine/ecs.md): entity handles and generations, archetype moves, chunk
/// layout and compaction, queries, the structural-change guard and the 0-byte gate.
/// </summary>
public sealed class WorldTests
{
    private struct Position
    {
        public Vector3 Value;
    }

    private struct Velocity
    {
        public Vector3 Value;
    }

    private struct Health
    {
        public int Value;
    }

    private struct Wide
    {
        public double A;
        public byte B;
    }

    private struct Bytes<T>
        where T : unmanaged
    {
        public T A;
    }

    private struct Static : ITag;

    private struct Hidden : ITag;

    private unsafe struct TooBig
    {
        public fixed byte Bytes[Chunk.SmallBytes];
    }

    [Fact]
    public void SpawnedComponentsReadBack()
    {
        using var world = new World();
        var a = world.Spawn(new Position { Value = new Vector3(1, 2, 3) }, new Health { Value = 7 });
        var b = world.Spawn(new Position { Value = new Vector3(4, 5, 6) });
        var empty = world.Spawn();

        Assert.Equal(3, world.EntityCount);
        Assert.True(world.IsAlive(a));
        Assert.Equal(new Vector3(1, 2, 3), world.Get<Position>(a).Value);
        Assert.Equal(7, world.Read<Health>(a).Value);
        Assert.Equal(new Vector3(4, 5, 6), world.Get<Position>(b).Value);
        Assert.True(world.Has<Position>(b));
        Assert.False(world.Has<Health>(b));
        Assert.False(world.Has<Position>(empty));

        world.Get<Health>(a).Value = 9;
        world.Set(b, new Position { Value = Vector3.One });
        Assert.Equal(9, world.Get<Health>(a).Value);
        Assert.Equal(Vector3.One, world.Get<Position>(b).Value);

        Assert.True(world.TryGet<Health>(a, out var health));
        Assert.Equal(9, health.Value);
        Assert.False(world.TryGet<Health>(b, out _));
    }

    [Fact]
    public void NullAndForeignHandlesAreNotAlive()
    {
        using var world = new World();
        using var other = new World();
        var entity = world.Spawn(new Health { Value = 1 });

        Assert.True(Entity.Null.IsNull);
        Assert.False(world.IsAlive(Entity.Null));
        Assert.False(world.IsAlive(default));
        Assert.False(other.IsAlive(entity));
        Assert.Throws<InvalidOperationException>(() => world.Get<Health>(Entity.Null));
        Assert.Throws<InvalidOperationException>(() => other.Get<Health>(entity));
        Assert.Equal(entity, Entity.FromBits(entity.Bits));
        Assert.Equal("0v1", entity.ToString());
    }

    [Fact]
    public void AStaleHandleFailsItsGenerationCheck()
    {
        using var world = new World();
        var first = world.Spawn(new Health { Value = 1 });
        world.Despawn(first);

        Assert.False(world.IsAlive(first));
        Assert.Throws<InvalidOperationException>(() => world.Get<Health>(first));
        Assert.Throws<InvalidOperationException>(() => world.Despawn(first));
        Assert.False(world.TryGet<Health>(first, out _));

        // The index is reused with a new generation: the old handle still names nothing.
        var second = world.Spawn(new Health { Value = 2 });
        Assert.Equal(first.Index, second.Index);
        Assert.NotEqual(first.Generation, second.Generation);
        Assert.NotEqual(first, second);
        Assert.False(world.IsAlive(first));
        Assert.Equal(2, world.Get<Health>(second).Value);
        Assert.Equal(1, world.EntityCount);
    }

    [Fact]
    public void AddAndRemoveMoveTheEntityAndKeepItsOtherValues()
    {
        using var world = new World();
        var mover = world.Spawn(new Position { Value = new Vector3(1, 2, 3) });
        var neighbour = world.Spawn(new Position { Value = new Vector3(9, 9, 9) });

        world.Add(mover, new Velocity { Value = Vector3.UnitX });
        world.Add<Static>(mover);
        Assert.True(world.Has<Velocity>(mover));
        Assert.True(world.Has<Static>(mover));
        Assert.Equal(new Vector3(1, 2, 3), world.Get<Position>(mover).Value);
        Assert.Equal(Vector3.UnitX, world.Get<Velocity>(mover).Value);
        Assert.Equal(new Vector3(9, 9, 9), world.Get<Position>(neighbour).Value);

        // Adding a component the entity has overwrites it and moves nothing.
        var archetypes = world.ArchetypeCount;
        world.Add(mover, new Velocity { Value = Vector3.UnitY });
        Assert.Equal(Vector3.UnitY, world.Get<Velocity>(mover).Value);
        Assert.Equal(archetypes, world.ArchetypeCount);

        Assert.True(world.Remove<Position>(mover));
        Assert.False(world.Remove<Position>(mover));
        Assert.False(world.Has<Position>(mover));
        Assert.Equal(Vector3.UnitY, world.Get<Velocity>(mover).Value);
        Assert.True(world.Remove<Static>(mover));
        Assert.True(world.Remove<Velocity>(mover));
        Assert.True(world.IsAlive(mover));
        Assert.Equal(2, world.EntityCount);
    }

    /// <summary>A row move copies each column by its size: every size with its own copy, and the general one.</summary>
    [Fact]
    public void MovedRowsKeepComponentsOfEverySize()
    {
        using var world = new World();
        var entities = new Entity[2_000]; // several chunks, so a removal also fills its row from another chunk
        for (var i = 0; i < entities.Length; i++)
        {
            var entity = entities[i] = world.Spawn(new Bytes<byte> { A = (byte)i }, new Bytes<uint> { A = (uint)i });
            world.Add(entity, new Bytes<ulong> { A = (ulong)i });
            world.Add(entity, new Bytes<(int, int, int)> { A = (i, i + 1, i + 2) });
            world.Add(entity, new Bytes<(long, long)> { A = (i, i + 1) });
            world.Add(entity, new Bytes<(long, long, int)> { A = (i, i + 1, i + 2) });
            world.Add<Static>(entity);
        }

        for (var i = 0; i < entities.Length; i += 3)
            world.Remove<Static>(entities[i]);
        for (var i = 1; i < entities.Length; i += 3)
            world.Despawn(entities[i]);

        for (var i = 0; i < entities.Length; i++)
        {
            if (i % 3 == 1)
                continue;
            var entity = entities[i];
            Assert.Equal(i % 3 == 2, world.Has<Static>(entity));
            Assert.Equal((byte)i, world.Read<Bytes<byte>>(entity).A);
            Assert.Equal((uint)i, world.Read<Bytes<uint>>(entity).A);
            Assert.Equal((ulong)i, world.Read<Bytes<ulong>>(entity).A);
            Assert.Equal((i, i + 1, i + 2), world.Read<Bytes<(int, int, int)>>(entity).A);
            Assert.Equal((i, i + 1), world.Read<Bytes<(long, long)>>(entity).A);
            Assert.Equal((i, i + 1, i + 2), world.Read<Bytes<(long, long, int)>>(entity).A);
        }
    }

    /// <summary>A moved-in row marks every column changed, also past the 8 columns that are marked with one store.</summary>
    [Fact]
    public void AMovedRowMarksMoreThanEightColumnsChanged()
    {
        using var world = new World();
        var entity = world.Spawn(new Bytes<byte>(), new Bytes<sbyte>(), new Bytes<short>(), new Bytes<ushort>());
        world.Add<Bytes<int>>(entity);
        world.Add<Bytes<uint>>(entity);
        world.Add<Bytes<long>>(entity);
        world.Add<Bytes<ulong>>(entity);
        world.Add<Bytes<float>>(entity);
        var since = world.ChangeTick;
        world.AdvanceChangeTick();
        world.Add<Bytes<double>>(entity);

        var chunks = 0;
        foreach (var chunk in world.Query<Bytes<byte>>())
        {
            chunks++;
            Assert.True(chunk.HasChanged<Bytes<byte>>(since));
            Assert.True(chunk.HasChanged<Bytes<ulong>>(since));
            Assert.True(chunk.HasChanged<Bytes<float>>(since));
            Assert.True(chunk.HasChanged<Bytes<double>>(since));
        }

        Assert.Equal(1, chunks);
    }

    /// <summary>The archetype of a typed spawn is remembered per world, and the order of the types does not matter.</summary>
    [Fact]
    public void SpawnFindsOneArchetypeForAnyOrderInEveryWorld()
    {
        using var first = new World();
        using var second = new World();
        foreach (var world in new[] { first, second, first })
        {
            var a = world.Spawn(new Bytes<int> { A = 1 }, new Bytes<long> { A = 2 });
            var b = world.Spawn(new Bytes<long> { A = 3 }, new Bytes<int> { A = 4 });
            Assert.Equal((1, 2L), (world.Read<Bytes<int>>(a).A, world.Read<Bytes<long>>(a).A));
            Assert.Equal((4, 3L), (world.Read<Bytes<int>>(b).A, world.Read<Bytes<long>>(b).A));
            Assert.Equal(2, world.ArchetypeCount); // the empty one and theirs
        }
    }

    [Fact]
    public void ChunksAre16KbAndTagsTakeNoRoom()
    {
        using var world = new World();

        // 8 bytes of handle + 4 of Health: 16384 / 12 entities per chunk.
        for (var i = 0; i < 1365; i++)
            world.Spawn(new Health { Value = i });
        Assert.Equal(1, world.ChunkCount);
        world.Spawn(new Health { Value = -1 });
        Assert.Equal(2, world.ChunkCount);

        // The same count fits with tags on top.
        using var tagged = new World();
        for (var i = 0; i < 1365; i++)
            tagged.Spawn(new Health { Value = i }, default(Static), default(Hidden));
        Assert.Equal(1, tagged.ChunkCount);
        Assert.Throws<InvalidOperationException>(() => tagged.Get<Static>(tagged.Spawn(default(Static))));
    }

    /// <summary>
    /// An archetype's ninth chunk and the ones after it are 128 KB; values survive moves between the sizes both ways, and
    /// each size is pooled for itself.
    /// </summary>
    [Fact]
    public void LargeArchetypesGetLargeChunks()
    {
        using var world = new World();
        const int small = 8 * 1365;
        const int large = 128 * 1024 / 12; // 8 bytes of handle + 4 of Health, less what aligning the column takes
        var entities = new Entity[small + large + 100];
        for (var i = 0; i < entities.Length; i++)
            entities[i] = world.Spawn(new Health { Value = i });
        Assert.Equal(10, world.ChunkCount);

        var counts = new List<int>();
        foreach (var chunk in world.Query<Health>())
            counts.Add(chunk.Count);
        Assert.All(counts.Take(8), static c => Assert.Equal(1365, c));
        Assert.InRange(counts[8], large - 16, large);

        for (var i = 0; i < entities.Length; i += 2)
            world.Add(entities[i], new Position { Value = new Vector3(i) });
        for (var i = 0; i < entities.Length; i++)
        {
            Assert.Equal(i, world.Read<Health>(entities[i]).Value);
            Assert.Equal(i % 2 == 0, world.Has<Position>(entities[i]));
            if (i % 2 == 0)
                Assert.Equal(i, world.Read<Position>(entities[i]).Value.Z);
        }

        foreach (var entity in entities)
            world.Despawn(entity);
        Assert.Equal(0, world.ChunkCount);
        var pooled = world.PooledChunkCount;
        for (var i = 0; i < entities.Length; i++)
            entities[i] = world.Spawn(new Health { Value = -i });
        Assert.Equal(pooled, world.PooledChunkCount + world.ChunkCount);
        Assert.Equal(-7, world.Read<Health>(entities[7]).Value);
        world.TrimExcess();
        Assert.Equal(0, world.PooledChunkCount);
    }

    [Fact]
    public void ColumnsAreAlignedForTheirType()
    {
        using var world = new World();
        for (var i = 0; i < 100; i++)
            world.Spawn(new Health { Value = i }, new Wide { A = i, B = (byte)i }, new Position { Value = new Vector3(i) });

        foreach (var chunk in world.Query<Wide, Health, Position>())
        {
            unsafe
            {
                fixed (Wide* wide = chunk.Column<Wide>())
                    Assert.Equal(0, (long)wide % sizeof(double));
                fixed (Health* health = chunk.Column<Health>())
                    Assert.Equal(0, (long)health % sizeof(int));
            }

            for (var i = 0; i < chunk.Count; i++)
            {
                Assert.Equal(chunk.Column<Health>()[i].Value, (int)chunk.Column<Wide>()[i].A);
                Assert.Equal(chunk.Column<Health>()[i].Value, (int)chunk.Column<Position>()[i].Value.X);
            }
        }
    }

    [Fact]
    public void AComponentLargerThanAChunkIsRefused()
    {
        using var world = new World();
        var error = Assert.Throws<ArgumentException>(() => world.Spawn(default(TooBig)));
        Assert.Contains(nameof(TooBig), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TwoComponentsOfOneTypeAreRefused()
    {
        using var world = new World();
        Assert.Throws<ArgumentException>(() => world.Spawn(new Health { Value = 1 }, new Health { Value = 2 }));
    }

    [Fact]
    public void DespawnKeepsEveryChunkButTheLastFull()
    {
        using var world = new World();
        const int perChunk = 1365;
        var entities = new List<Entity>();
        for (var i = 0; i < (perChunk * 3) + 10; i++)
            entities.Add(world.Spawn(new Health { Value = i }));
        Assert.Equal(4, world.ChunkCount);

        // Despawn from the front: rows of the first chunks are refilled from the last chunk.
        for (var i = 0; i < 30; i++)
            world.Despawn(entities[i]);

        Assert.Equal(3, world.ChunkCount);
        Assert.Equal(1, world.PooledChunkCount);
        var counts = new List<int>();
        foreach (var chunk in world.Query<Health>())
            counts.Add(chunk.Count);
        Assert.Equal([perChunk, perChunk, perChunk - 20], counts);

        // Every survivor still resolves to its own value, and each chunk row names the entity stored there.
        for (var i = 30; i < entities.Count; i++)
            Assert.Equal(i, world.Get<Health>(entities[i]).Value);
        foreach (var chunk in world.Query<Health>())
        {
            for (var row = 0; row < chunk.Count; row++)
                Assert.Equal(chunk.Column<Health>()[row].Value, world.Get<Health>(chunk.Entities[row]).Value);
        }

        world.TrimExcess();
        Assert.Equal(0, world.PooledChunkCount);
    }

    [Fact]
    public void QueriesFilterByComponentsAndTags()
    {
        using var world = new World();
        world.Spawn(new Position(), new Velocity());
        world.Spawn(new Position(), new Velocity(), default(Static));
        world.Spawn(new Position());
        world.Spawn(new Health());

        Assert.Equal(3, world.Query<Position>().EntityCount);
        Assert.Equal(2, world.Query<Position, Velocity>().EntityCount);
        Assert.Equal(1, world.Query<Position, Velocity, Static>().EntityCount);
        Assert.Equal(1, world.QueryBuilder().With<Position>().Without<Velocity>().Build().EntityCount);
        Assert.Equal(1, world.QueryBuilder().With<Position>().With<Velocity>().Without<Static>().Build().EntityCount);
        Assert.True(world.Query<Health, Position>().IsEmpty);
        Assert.Throws<InvalidOperationException>(() => world.QueryBuilder().With<Static>().Without<Static>().Build());

        foreach (var chunk in world.Query<Position>())
        {
            Assert.True(chunk.Has<Position>());
            Assert.Equal(chunk.Has<Velocity>(), chunk.TryGetColumn<Velocity>(out _));
            Assert.False(chunk.Has<Health>());
        }
    }

    [Fact]
    public void AQueryIsCachedPerFilterAndSeesLaterArchetypes()
    {
        using var world = new World();
        var query = world.Query<Position, Velocity>();
        Assert.Same(query, world.Query<Velocity, Position>());
        Assert.Same(query, world.QueryBuilder().With<Velocity>().With<Position>().Build());
        Assert.NotSame(query, world.Query<Position>());
        Assert.True(query.IsEmpty);

        world.Spawn(new Position(), new Velocity());
        world.Spawn(new Position(), new Velocity(), new Health());
        Assert.Equal(2, query.EntityCount);
        Assert.Equal(2, query.ChunkCount);
    }

    [Fact]
    public void AChunkWithoutTheAskedColumnSaysWhatItHas()
    {
        using var world = new World();
        world.Spawn(new Position(), default(Static));
        foreach (var chunk in world.Query<Position>())
        {
            var view = chunk;
            var missing = Assert.Throws<InvalidOperationException>(() => view.Column<Health>());
            Assert.Contains(nameof(Position), missing.Message, StringComparison.Ordinal);
            Assert.Throws<InvalidOperationException>(() => view.Column<Static>());
        }
    }

    [Fact]
    public void StructuralChangesAreRefusedWhileAQueryIterates()
    {
        using var world = new World();
        var entity = world.Spawn(new Position());
        foreach (var chunk in world.Query<Position>())
        {
            Assert.Throws<InvalidOperationException>(() => world.Spawn(new Position()));
            Assert.Throws<InvalidOperationException>(() => world.Despawn(entity));
            Assert.Throws<InvalidOperationException>(() => world.Add(entity, new Velocity()));
            Assert.Throws<InvalidOperationException>(() => world.Remove<Position>(entity));
            Assert.Throws<InvalidOperationException>(world.Dispose);

            // Values are not structure.
            world.Set(entity, new Position { Value = Vector3.One });
            world.Add(entity, new Position { Value = Vector3.UnitZ });
            chunk.Column<Position>()[0].Value += Vector3.UnitZ;
        }

        // The guard ends with the loop, also when the loop is left early.
        foreach (var chunk in world.Query<Position>())
            break;
        world.Add(entity, new Velocity());
        Assert.Equal(new Vector3(0, 0, 2), world.Get<Position>(entity).Value);
    }

    [Fact]
    public void ADisposedWorldRefusesUse()
    {
        var world = new World();
        var entity = world.Spawn(new Position());
        var query = world.Query<Position>();
        world.Dispose();
        world.Dispose();

        Assert.False(world.IsAlive(entity));
        Assert.Equal(0, world.ChunkCount);
        Assert.Throws<ObjectDisposedException>(() => world.Spawn());
        Assert.Throws<ObjectDisposedException>(() => world.Get<Position>(entity));
        Assert.Throws<ObjectDisposedException>(() => query.EntityCount);
        Assert.Throws<ObjectDisposedException>(() => world.Query<Position>());
    }

    [Fact]
    public void RandomChangesMatchAModel()
    {
        using var world = new World();
        var random = new Random(356);
        var model = new Dictionary<Entity, (int? Health, Vector3? Position, bool Static)>();
        var alive = new List<Entity>();
        var dead = new List<Entity>();

        for (var step = 0; step < 60_000; step++)
        {
            var action = random.Next(10);
            if (action < 4 || alive.Count == 0)
            {
                var health = random.Next();
                var entity = random.Next(3) switch
                {
                    0 => world.Spawn(),
                    1 => world.Spawn(new Health { Value = health }),
                    _ => world.Spawn(new Health { Value = health }, new Position { Value = new Vector3(health) }),
                };
                model[entity] = (world.Has<Health>(entity) ? health : null, world.Has<Position>(entity) ? new Vector3(health) : null, false);
                alive.Add(entity);
                continue;
            }

            var slot = random.Next(alive.Count);
            var target = alive[slot];
            var state = model[target];
            switch (action)
            {
                case 4 or 5:
                    world.Despawn(target);
                    model.Remove(target);
                    alive[slot] = alive[^1];
                    alive.RemoveAt(alive.Count - 1);
                    dead.Add(target);
                    break;
                case 6:
                    state.Health = random.Next();
                    world.Add(target, new Health { Value = state.Health.Value });
                    model[target] = state;
                    break;
                case 7:
                    Assert.Equal(state.Health.HasValue, world.Remove<Health>(target));
                    state.Health = null;
                    model[target] = state;
                    break;
                case 8:
                    if (state.Position.HasValue)
                    {
                        world.Remove<Position>(target);
                        state.Position = null;
                    }
                    else
                    {
                        state.Position = new Vector3(step);
                        world.Add(target, new Position { Value = state.Position.Value });
                    }

                    model[target] = state;
                    break;
                default:
                    if (state.Static)
                        world.Remove<Static>(target);
                    else
                        world.Add<Static>(target);
                    state.Static = !state.Static;
                    model[target] = state;
                    break;
            }
        }

        Assert.Equal(model.Count, world.EntityCount);
        foreach (var (entity, state) in model)
        {
            Assert.True(world.IsAlive(entity));
            Assert.Equal(state.Health.HasValue, world.TryGet<Health>(entity, out var health));
            Assert.Equal(state.Health ?? 0, health.Value);
            Assert.Equal(state.Position.HasValue, world.TryGet<Position>(entity, out var position));
            Assert.Equal(state.Position ?? default, position.Value);
            Assert.Equal(state.Static, world.Has<Static>(entity));
        }

        Assert.All(dead, entity => Assert.False(world.IsAlive(entity)));

        // The queries see exactly the model's entities, each once.
        var seen = new HashSet<Entity>();
        foreach (var chunk in world.Query<Health>())
        {
            var healths = chunk.ReadColumn<Health>();
            for (var row = 0; row < chunk.Count; row++)
            {
                Assert.True(seen.Add(chunk.Entities[row]));
                Assert.Equal(model[chunk.Entities[row]].Health, healths[row].Value);
            }
        }

        Assert.Equal(model.Values.Count(state => state.Health.HasValue), seen.Count);
        Assert.Equal(
            model.Values.Count(state => state.Position.HasValue && !state.Static),
            world.QueryBuilder().With<Position>().Without<Static>().Build().EntityCount);
    }

    [Fact]
    public void SteadyStateUseAllocatesNothing()
    {
        using var world = new World();
        var entities = new Entity[20_000];
        for (var i = 0; i < entities.Length; i++)
            entities[i] = world.Spawn(new Position { Value = new Vector3(i) }, new Velocity { Value = Vector3.UnitX });

        void Frame()
        {
            // A system: iterate the columns.
            foreach (var chunk in world.Query<Position, Velocity>())
            {
                var positions = chunk.Column<Position>();
                var velocities = chunk.ReadColumn<Velocity>();
                for (var i = 0; i < positions.Length; i++)
                    positions[i].Value += velocities[i].Value;
            }

            // Random access, archetype moves both ways, and despawn with respawn, over whole chunks.
            for (var i = 0; i < entities.Length; i += 3)
            {
                world.Get<Position>(entities[i]).Value.Y += 1;
                world.Add(entities[i], new Health { Value = i });
                world.Add<Static>(entities[i]);
            }

            for (var i = 0; i < entities.Length; i += 3)
            {
                world.Remove<Health>(entities[i]);
                world.Remove<Static>(entities[i]);
                world.Despawn(entities[i]);
                entities[i] = world.Spawn(new Position(), new Velocity());
            }
        }

        Frame();
        Frame();
        Assert.Equal(0, AllocationGate.SmallestWindow(Frame));
        Assert.Equal(entities.Length, world.EntityCount);
    }

    // The columns are in the order of their types' ids, so the last of eight and more have to be marked as the first is.
    [Fact]
    public void ANewRowMarksEveryColumn()
    {
        using var world = new World();
        var entity = world.Spawn(new Bytes<byte>(), new Bytes<short>(), new Bytes<int>(), new Bytes<long>());
        world.Add(entity, new Bytes<float>());
        world.Add(entity, new Bytes<double>());
        world.Add(entity, new Bytes<ushort>());
        world.Add(entity, new Bytes<ulong>());
        AllChange();
        world.Add(entity, new Bytes<sbyte>()); // more than eight
        AllChange();

        void AllChange()
        {
            var before = world.ChangeTick;
            world.AdvanceChangeTick();
            var copy = world.Spawn(new Bytes<byte>(), new Bytes<short>(), new Bytes<int>(), new Bytes<long>());
            world.Add(copy, new Bytes<float>());
            world.Add(copy, new Bytes<double>());
            world.Add(copy, new Bytes<ushort>());
            world.Add(copy, new Bytes<ulong>());
            if (world.Has<Bytes<sbyte>>(entity))
                world.Add(copy, new Bytes<sbyte>());
            foreach (var chunk in world.Query<Bytes<ulong>>())
            {
                if (!chunk.Entities.Contains(copy))
                    continue;
                Assert.True(chunk.HasChanged<Bytes<byte>>(before));
                Assert.True(chunk.HasChanged<Bytes<short>>(before));
                Assert.True(chunk.HasChanged<Bytes<int>>(before));
                Assert.True(chunk.HasChanged<Bytes<long>>(before));
                Assert.True(chunk.HasChanged<Bytes<float>>(before));
                Assert.True(chunk.HasChanged<Bytes<double>>(before));
                Assert.True(chunk.HasChanged<Bytes<ushort>>(before));
                Assert.True(chunk.HasChanged<Bytes<ulong>>(before));
            }

            world.Despawn(copy);
        }
    }

    [Fact]
    public void AGroupHasItsOwnChunks()
    {
        using var world = new World();
        var entities = Enumerable.Range(0, 3000).Select(i => world.Spawn(new Position { Value = new Vector3(i) }, new Velocity { Value = new Vector3(-i) })).ToArray();
        for (var i = 0; i < entities.Length; i++)
            world.SetGroup(entities[i], i % 7 == 0 ? null : i % 7);
        Check(i => i % 7 == 0 ? null : i % 7);

        for (var i = 0; i < entities.Length; i++)
            world.SetGroup(entities[i], i % 2 == 0 ? 40 + i % 3 : null);
        Check(i => i % 2 == 0 ? 40 + i % 3 : null);
        var archetypes = world.ArchetypeCount;
        for (var i = 0; i < entities.Length; i++)
            world.SetGroup(entities[i], i % 2 == 0 ? 90 + i % 3 : null);
        Assert.Equal(archetypes, world.ArchetypeCount); // new groups take the places of emptied ones

        void Check(Func<int, long?> group)
        {
            Assert.Equal(entities.Length, world.EntityCount);
            var seen = 0;
            foreach (var chunk in world.Query<Position, Velocity>())
            {
                var positions = chunk.ReadColumn<Position>();
                var velocities = chunk.ReadColumn<Velocity>();
                for (var row = 0; row < chunk.Count; row++, seen++)
                {
                    var i = (int)positions[row].Value.X;
                    Assert.Equal(entities[i], chunk.Entities[row]);
                    Assert.Equal(-i, velocities[row].Value.X);
                    Assert.Equal(group((int)positions[0].Value.X), group(i));
                    Assert.Equal(group(i), world.GroupOf(entities[i]));
                }
            }

            Assert.Equal(entities.Length, seen);
        }
    }

    [Fact]
    public void AnEntityInAGroupKeepsItsComponents()
    {
        using var world = new World();
        var entity = world.Spawn(new Position { Value = new Vector3(1) });
        world.SetGroup(entity, 5);
        Assert.Throws<InvalidOperationException>(() => world.Add(entity, new Velocity()));
        Assert.Throws<InvalidOperationException>(() => world.Remove<Position>(entity));
        world.Add(entity, new Position { Value = new Vector3(2) }); // it has one: overwritten
        Assert.Equal(2, world.Read<Position>(entity).Value.X);
        world.SetGroup(entity, null);
        world.Add(entity, new Velocity { Value = new Vector3(3) });
        Assert.Equal(3, world.Read<Velocity>(entity).Value.X);

        world.SetGroup(entity, 5);
        world.Despawn(entity);
        Assert.Equal(0, world.EntityCount);
        foreach (var chunk in world.Query<Position>())
            Assert.Fail($"{chunk.Count} left");
    }

    [Fact]
    public void AnEntityThatEntersANewGroupAllocatesNothing()
    {
        Assert.Equal(0, AllocationGate.SmallestScenario(static () =>
        {
            using var world = new World();
            var entity = world.Spawn(new Position { Value = new Vector3(1) });
            world.SetGroup(entity, 1);
            var before = GC.GetAllocatedBytesForCurrentThread(); // alloc-direct: a world's first crossing happens once
            world.SetGroup(entity, 2);
            return GC.GetAllocatedBytesForCurrentThread() - before; // alloc-direct: as above
        }));
    }
}

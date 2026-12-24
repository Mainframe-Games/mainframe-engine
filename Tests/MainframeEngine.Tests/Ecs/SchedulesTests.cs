using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Ecs;

internal struct SimPosition
{
    public Vector3 Value;
}

internal struct SimVelocity
{
    public Vector3 Value;
}

internal struct SimLife
{
    public int Frames;
}

internal struct SimTouched
{
    public int Count;
}

internal struct SimFrozen : ITag;

internal struct SimStep
{
    public float Delta;
}

internal struct SimSpawner
{
    public uint State;
    public int PerFrame;
}

internal struct SimLog
{
    public int Order;
    public int FirstAt;
    public int SecondAt;
}

/// <summary>A small simulation written as <c>[System]</c> methods: the generator's output is what the tests run.</summary>
internal static partial class SimSystems
{
    [System(Schedule.FixedUpdate)]
    [Without(typeof(SimFrozen))]
    private static void Integrate(ref SimPosition position, in SimVelocity velocity, Res<SimStep> step) =>
        position.Value += velocity.Value * step.Value.Delta;

    /// <summary>Per chunk: whole columns at once.</summary>
    [System(Schedule.FixedUpdate)]
    private static void Bounce(Span<SimVelocity> velocities, ReadOnlySpan<SimPosition> positions)
    {
        for (var i = 0; i < velocities.Length; i++)
        {
            ref var velocity = ref velocities[i];
            if (positions[i].Value.LengthSquared() > 50f * 50f && Vector3.Dot(positions[i].Value, velocity.Value) > 0f)
                velocity.Value = -velocity.Value;
        }
    }

    [System(Schedule.FixedUpdate)]
    private static void Age(ref SimLife life) => life.Frames--;

    [System(Schedule.FixedUpdate)]
    [After(typeof(SimSystems), nameof(Age))]
    private static void Reap(Entity entity, in SimLife life, Commands commands)
    {
        if (life.Frames <= 0)
            commands.Despawn(entity);
    }

    /// <summary>No components: runs once per frame.</summary>
    [System(Schedule.FixedUpdate)]
    private static void Spawn(ResMut<SimSpawner> spawner, Commands commands)
    {
        ref var state = ref spawner.Value;
        for (var i = 0; i < state.PerFrame; i++)
        {
            var velocity = new Vector3(Next(ref state.State), Next(ref state.State), Next(ref state.State)) * 20f;
            commands.Spawn(new SimPosition(), new SimVelocity { Value = velocity }, new SimLife { Frames = 30 + (int)(state.State % 90) });
        }
    }

    [System]
    [Changed(typeof(SimPosition))]
    private static void CountMoves(in SimPosition position, ref SimTouched touched) => touched.Count++;

    private static float Next(ref uint state)
    {
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        return (state & 0xFFFF) / 32768f - 1f;
    }
}

internal static partial class OrderSystems
{
    [System(Schedule.PostUpdate)]
    [Before(typeof(OrderSystems), nameof(Alpha))]
    private static void Zulu(ResMut<SimLog> log) => log.Value.FirstAt = ++log.Value.Order;

    [System(Schedule.PostUpdate)]
    private static void Alpha(ResMut<SimLog> log) => log.Value.SecondAt = ++log.Value.Order;
}

internal struct SimCount
{
    public int Value;
}

internal static partial class SyncSystems
{
    [System]
    private static void Make(Commands commands) => commands.Spawn(new SimLife());

    [System]
    [After(typeof(SyncSystems), nameof(Make))]
    private static void Count(in SimLife life, ResMut<SimCount> count) => count.Value.Value++;
}

internal static partial class LateSystems
{
    /// <summary>The component it filters by is not a parameter; it still has to be ordered against its writer.</summary>
    [System]
    [Changed(typeof(SimLife))]
    [Before(typeof(LateSystems), nameof(Write))]
    private static void Watch(ResMut<SimCount> count, Entity entity) => count.Value.Value++;

    [System]
    private static void Write(ref SimLife life) => life.Frames++;
}

internal struct SimChaser
{
    public Entity Target;
}

internal static partial class WholeWorldSystems
{
    [System]
    private static void Ask(Res<SimCount> count, EventWriter<SimSpawner> asked, Commands commands)
    {
        commands.Spawn(new SimLife());
        if (count.Value.Value == 0)
            asked.Send(new SimSpawner { PerFrame = 3 });
    }

    [System]
    private static void Build(World world, EventReader<SimSpawner> asked, ResMut<SimCount> count, Commands commands)
    {
        foreach (ref readonly var it in asked)
        {
            for (var i = 0; i < it.PerFrame; i++)
                world.Spawn(new SimLife());
            commands.Spawn(new SimLife());
        }

        count.Value.Value = world.Query<SimLife>().EntityCount;
    }

    [System]
    private static void Count(ref SimLife life) => life.Frames++;
}

internal static partial class LookupSystems
{
    [System]
    private static void Chase(ref SimVelocity velocity, in SimChaser chaser, Lookup<SimPosition> positions) =>
        velocity.Value = positions.TryGet(chaser.Target, out var target) ? target.Value : -Vector3.One;

    [System]
    private static void Drag(in SimChaser chaser, LookupMut<SimLife> lives)
    {
        if (lives.Has(chaser.Target))
            lives[chaser.Target].Frames++;
    }

    [System]
    private static void Move(ref SimPosition position) => position.Value.X++;

    [System]
    private static void Live(ref SimLife life) => life.Frames += 10;
}

/// <summary>
/// Systems and schedules (issue #358, docs/engine/ecs.md#systems): generated systems run over their entities,
/// systems that conflict never run together, ordering and change filters hold, commands apply at sync points, a run
/// gives the same world on any number of workers, and a steady frame allocates nothing.
/// </summary>
public sealed class SchedulesTests
{
    private static int s_active;
    private static int s_overlaps;

    [Fact]
    public void GeneratedSystemsRunOverTheirEntities()
    {
        using var world = new World();
        using var jobs = new JobScheduler(2, "Test job worker");
        var schedules = new Schedules(world, jobs);
        SimSystems.AddSystems(schedules);
        world.SetResource(new SimStep { Delta = 0.5f });
        world.SetResource(new SimSpawner { State = 1, PerFrame = 0 });

        var moving = world.Spawn(new SimPosition(), new SimVelocity { Value = new Vector3(2f, 0f, 0f) });
        var frozen = world.Spawn(new SimPosition(), new SimVelocity { Value = Vector3.One });
        world.Add<SimFrozen>(frozen);
        var still = world.Spawn(new SimPosition { Value = Vector3.UnitY });

        schedules.Run(Schedule.FixedUpdate);
        schedules.Run(Schedule.FixedUpdate);

        Assert.Equal(new Vector3(2f, 0f, 0f), world.Read<SimPosition>(moving).Value);
        Assert.Equal(Vector3.Zero, world.Read<SimPosition>(frozen).Value);
        Assert.Equal(Vector3.UnitY, world.Read<SimPosition>(still).Value);
        Assert.Equal(5, schedules.Count(Schedule.FixedUpdate));
        Assert.Equal(1, schedules.Count(Schedule.Update));
    }

    [Fact]
    public void ConflictingSystemsWaitForEachOther()
    {
        using var world = new World();
        var schedules = new Schedules(world);
        SimSystems.AddSystems(schedules);

        // Bounce writes velocity, which Integrate reads, and reads positions, which Integrate writes. Reap reads the
        // life Age writes. Spawn records commands, as Reap does.
        const string Sim = "MainframeEngine.Tests.Ecs.SimSystems.";
        Assert.Equal(
            $"{Sim}Age\n{Sim}Bounce\n{Sim}Integrate <- {Sim}Bounce\n{Sim}Reap <- {Sim}Age\n{Sim}Spawn <- {Sim}Reap\n",
            schedules.Describe(Schedule.FixedUpdate));
    }

    [Fact]
    public void SystemsLookUpComponentsOfOtherEntities()
    {
        using var world = new World();
        using var jobs = new JobScheduler(2, "Test job worker");
        var schedules = new Schedules(world, jobs);
        LookupSystems.AddSystems(schedules);
        var target = world.Spawn(new SimPosition { Value = Vector3.UnitY }, new SimLife());
        var first = world.Spawn(new SimVelocity(), new SimChaser { Target = target }); // has no position itself
        var second = world.Spawn(new SimVelocity(), new SimChaser { Target = target });

        schedules.Run(Schedule.Update);
        Assert.Equal(Vector3.UnitY, world.Read<SimVelocity>(first).Value);
        Assert.Equal(12, world.Read<SimLife>(target).Frames);

        world.Despawn(target);
        schedules.Run(Schedule.Update);
        Assert.Equal(-Vector3.One, world.Read<SimVelocity>(second).Value);

        const string Systems = "MainframeEngine.Tests.Ecs.LookupSystems."; // neither lookup runs beside a system that writes what it looks up
        Assert.Equal($"{Systems}Chase\n{Systems}Drag\n{Systems}Live <- {Systems}Drag\n{Systems}Move <- {Systems}Chase\n", schedules.Describe(Schedule.Update));
    }

    [Fact]
    public void ASystemThatTakesTheWorldRunsAloneAndChangesIt()
    {
        using var world = new World();
        using var jobs = new JobScheduler(2, "Test job worker");
        var schedules = new Schedules(world, jobs);
        WholeWorldSystems.AddSystems(schedules);
        world.SetResource(default(SimCount));

        schedules.Run(Schedule.Update);
        Assert.Equal(4, world.Resource<SimCount>().Value); // what Ask spawned is there already, its own command not yet
        foreach (var chunk in world.Query<SimLife>())
        {
            foreach (ref readonly var life in chunk.ReadColumn<SimLife>())
                Assert.Equal(1, life.Frames);
        }

        schedules.Run(Schedule.Update); // the event is read once
        Assert.Equal(6, world.Resource<SimCount>().Value);

        const string Systems = "MainframeEngine.Tests.Ecs.WholeWorldSystems.";
        Assert.Equal($"{Systems}Ask\n-- sync\n{Systems}Build\n-- sync\n{Systems}Count\n", schedules.Describe(Schedule.Update));

        void Window()
        {
            for (var frame = 0; frame < 100; frame++)
                schedules.Run(Schedule.PostUpdate);
        }

        schedules.Add(new Idle());
        Window();
        Assert.Equal(0, AllocationGate.SmallestWindow(Window, elsewhere: () => jobs.WorkerAllocatedBytes));
        Assert.Throws<InvalidOperationException>(() => schedules.Add(new Greedy()));
    }

    [Fact]
    public void ASystemAfterOneWithCommandsSeesThemApplied()
    {
        using var world = new World();
        using var jobs = new JobScheduler(2, "Test job worker");
        var schedules = new Schedules(world, jobs);
        SyncSystems.AddSystems(schedules);
        world.SetResource(default(SimCount));

        schedules.Run(Schedule.Update);

        Assert.Equal(1, world.Resource<SimCount>().Value);
        const string Sync = "MainframeEngine.Tests.Ecs.SyncSystems.";
        Assert.Equal($"{Sync}Make\n-- sync\n{Sync}Count\n", schedules.Describe(Schedule.Update));
    }

    [Fact]
    public void ChangedSeesWritersThatRunLaterInTheSameSchedule()
    {
        using var world = new World();
        using var jobs = new JobScheduler(2, "Test job worker");
        var schedules = new Schedules(world, jobs);
        LateSystems.AddSystems(schedules);
        world.SetResource(default(SimCount));
        world.Spawn(new SimLife());

        // Watch runs before Write in every frame, and has to see last frame's write each time.
        for (var frame = 1; frame <= 10; frame++)
        {
            schedules.Run(Schedule.Update);
            Assert.Equal(frame, world.Resource<SimCount>().Value);
        }
    }

    [Fact]
    public void TwoWritersNeverRunTogether()
    {
        using var world = new World();
        using var jobs = new JobScheduler(3, "Test job worker");
        var schedules = new Schedules(world, jobs);
        for (var i = 0; i < 4; i++)
            schedules.Add(new Writer($"writer {i}"));
        for (var i = 0; i < 5000; i++)
            world.Spawn(new SimLife { Frames = 0 });

        s_overlaps = 0;
        for (var frame = 0; frame < 200; frame++)
            schedules.Run(Schedule.Update);

        Assert.Equal(0, s_overlaps);
        Assert.Equal("writer 0\nwriter 1 <- writer 0\nwriter 2 <- writer 1\nwriter 3 <- writer 2\n", schedules.Describe(Schedule.Update));
        var total = 0L;
        foreach (var chunk in world.Query<SimLife>())
        {
            foreach (ref readonly var life in chunk.ReadColumn<SimLife>())
                total += life.Frames;
        }

        Assert.Equal(5000L * 4 * 200, total);
    }

    [Fact]
    public void BeforeAndAfterOrderSystems()
    {
        using var world = new World();
        var schedules = new Schedules(world);
        OrderSystems.AddSystems(schedules);
        world.SetResource(default(SimLog));

        schedules.Run(Schedule.PostUpdate);

        Assert.Equal(1, world.Resource<SimLog>().FirstAt);
        Assert.Equal(2, world.Resource<SimLog>().SecondAt);
    }

    [Fact]
    public void OrderingMistakesAreReported()
    {
        using var world = new World();
        var circle = new Schedules(world);
        circle.Add(new Ordered("a", after: "b"));
        circle.Add(new Ordered("b", after: "a"));
        var error = Assert.Throws<InvalidOperationException>(() => circle.Run(Schedule.Update));
        Assert.Contains("circle", error.Message, StringComparison.Ordinal);

        var missing = new Schedules(world);
        missing.Add(new Ordered("a", after: "nowhere"));
        error = Assert.Throws<InvalidOperationException>(() => missing.Run(Schedule.Update));
        Assert.Contains("nowhere", error.Message, StringComparison.Ordinal);

        Assert.Throws<InvalidOperationException>(() => missing.Add(new Ordered("a", after: "a")));
    }

    /// <summary>
    /// Large chunks are split between the threads: every entity is visited once with its own row, and a system that runs
    /// on one thread gets whole chunks.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void LargeChunksAreSplitAndEveryRowIsVisitedOnce(int workers)
    {
        using var world = new World();
        using var jobs = new JobScheduler(workers, "Test job worker");
        var schedules = new Schedules(world, jobs);
        var counts = new Slices("Slices", sequential: false);
        var whole = new Slices("Whole", sequential: true);
        schedules.Add(counts);
        schedules.Add(whole);
        world.SetResource(default(SimLog));
        var entities = new Entity[100_000];
        for (var i = 0; i < entities.Length; i++)
            entities[i] = world.Spawn(new SimLife { Frames = i }, default(SimTouched));

        schedules.Run(Schedule.Update);
        schedules.Run(Schedule.Update);

        for (var i = 0; i < entities.Length; i++)
            Assert.Equal((i, 4), (world.Read<SimLife>(entities[i]).Frames, world.Read<SimTouched>(entities[i]).Count));
        Assert.Equal(0, counts.Mismatches + whole.Mismatches);
        Assert.Equal(2 * world.ChunkCount, whole.Calls);
        if (workers > 0)
            Assert.True(counts.Calls > whole.Calls, $"{counts.Calls} pieces of {world.ChunkCount} chunks");
    }

    [Fact]
    public void ChangedSystemsSkipChunksNothingWrote()
    {
        using var world = new World();
        var schedules = new Schedules(world);
        SimSystems.AddSystems(schedules);
        var entity = world.Spawn(new SimPosition(), new SimTouched());

        schedules.Run(Schedule.Update); // new rows count as changed
        schedules.Run(Schedule.Update);
        schedules.Run(Schedule.Update);
        Assert.Equal(1, world.Read<SimTouched>(entity).Count);

        world.Get<SimPosition>(entity).Value = Vector3.One;
        schedules.Run(Schedule.Update);
        schedules.Run(Schedule.Update);
        Assert.Equal(2, world.Read<SimTouched>(entity).Count);
    }

    [Fact]
    public void CommandsAreAppliedWhenRunReturns()
    {
        using var world = new World();
        using var jobs = new JobScheduler(2, "Test job worker");
        var schedules = new Schedules(world, jobs);
        SimSystems.AddSystems(schedules);
        world.SetResource(new SimStep { Delta = 1f });
        world.SetResource(new SimSpawner { State = 7, PerFrame = 3 });
        var dying = world.Spawn(new SimLife { Frames = 1 });

        schedules.Run(Schedule.FixedUpdate);

        Assert.False(world.IsAlive(dying));
        Assert.Equal(3, world.Query<SimPosition, SimVelocity, SimLife>().EntityCount);
    }

    [Fact]
    public void ASystemsExceptionIsRethrownAndTheWorldStaysUsable()
    {
        using var world = new World();
        using var jobs = new JobScheduler(2, "Test job worker");
        var schedules = new Schedules(world, jobs);
        schedules.Add(new Failing());
        world.Spawn(new SimLife());

        Assert.Throws<FormatException>(() => schedules.Run(Schedule.Update));

        world.Spawn(new SimLife()); // not left iterating
        Assert.Equal(2, world.Query<SimLife>().EntityCount);
    }

    [Fact]
    public void AMissingResourceNamesItself()
    {
        using var world = new World();
        var schedules = new Schedules(world);
        SimSystems.AddSystems(schedules);

        var error = Assert.Throws<InvalidOperationException>(() => schedules.Run(Schedule.FixedUpdate));
        Assert.Contains("SetResource", error.Message, StringComparison.Ordinal);
        world.Spawn(new SimLife());
    }

    [Fact]
    public void SchedulerIsDeterministicAcrossWorkerCounts()
    {
        var none = Simulate(workers: 0);
        Assert.Equal(none, Simulate(workers: 1));
        Assert.Equal(none, Simulate(workers: 9));
        Assert.True(none.Entities > 1000, $"{none.Entities} entities");
    }

    [Fact]
    public void ASteadyFrameAllocatesNothing()
    {
        using var world = new World();
        using var jobs = new JobScheduler(3, "Test job worker");
        var schedules = new Schedules(world, jobs);
        SimSystems.AddSystems(schedules);
        world.SetResource(new SimStep { Delta = 1f / 60f });
        world.SetResource(new SimSpawner { State = 2463534242, PerFrame = 20 });

        void Window()
        {
            for (var frame = 0; frame < 600; frame++)
            {
                schedules.Run(Schedule.FixedUpdate);
                schedules.Run(Schedule.Update);
            }
        }

        Window();
        var allocated = AllocationGate.SmallestWindow(Window, elsewhere: () => jobs.WorkerAllocatedBytes);

        Assert.True(allocated == 0, $"{allocated} B over 600 frames of 6 systems");
    }

    private static (int Entities, ulong Hash) Simulate(int workers)
    {
        using var world = new World();
        using var jobs = new JobScheduler(workers, "Test job worker");
        var schedules = new Schedules(world, jobs);
        SimSystems.AddSystems(schedules);
        world.SetResource(new SimStep { Delta = 1f / 60f });
        world.SetResource(new SimSpawner { State = 2463534242, PerFrame = 40 });
        for (var i = 0; i < 500; i++)
            world.Spawn(new SimPosition { Value = new Vector3(i, 0f, 0f) }, new SimTouched());

        for (var frame = 0; frame < 600; frame++)
        {
            schedules.Run(Schedule.FixedUpdate);
            schedules.Run(Schedule.Update);
        }

        // Entity handles, row order and every value: any difference in what ran when shows up here.
        var hash = 14695981039346656037UL;
        var entities = 0;
        foreach (var chunk in world.Query<SimPosition>())
        {
            var positions = chunk.ReadColumn<SimPosition>();
            for (var i = 0; i < chunk.Count; i++)
            {
                entities++;
                hash = Mix(hash, chunk.Entities[i].Bits);
                hash = Mix(hash, BitConverter.SingleToUInt32Bits(positions[i].Value.X));
                hash = Mix(hash, BitConverter.SingleToUInt32Bits(positions[i].Value.Y));
                hash = Mix(hash, BitConverter.SingleToUInt32Bits(positions[i].Value.Z));
            }
        }

        foreach (var chunk in world.Query<SimVelocity, SimLife>())
        {
            var velocities = chunk.ReadColumn<SimVelocity>();
            var lives = chunk.ReadColumn<SimLife>();
            for (var i = 0; i < chunk.Count; i++)
            {
                hash = Mix(hash, BitConverter.SingleToUInt32Bits(velocities[i].Value.X));
                hash = Mix(hash, (ulong)lives[i].Frames);
            }
        }

        foreach (var chunk in world.Query<SimTouched>())
        {
            foreach (ref readonly var touched in chunk.ReadColumn<SimTouched>())
                hash = Mix(hash, (ulong)touched.Count);
        }

        return (entities, hash);
    }

    private static ulong Mix(ulong hash, ulong value) => (hash ^ value) * 1099511628211UL;

    /// <summary>Counts its visits per entity and checks that the columns and the handles of a view belong together.</summary>
    private sealed class Slices(string name, bool sequential) : EcsSystem
    {
        public int Calls;
        public int Mismatches;
        private World? _world;

        public override string Name => name;

        public override Schedule Schedule => Schedule.Update;

        protected override void Describe(SystemAccess access)
        {
            access.Read<SimLife>().Write<SimTouched>();
            if (sequential)
                access.WriteResource<SimLog>();
        }

        protected override void Bind(World world) => _world = world;

        protected override void Execute(ChunkView chunk)
        {
            Interlocked.Increment(ref Calls);
            var lives = chunk.ReadColumn<SimLife>();
            var touched = chunk.Column<SimTouched>();
            var entities = chunk.Entities;
            for (var i = 0; i < chunk.Count; i++)
            {
                touched[i].Count++;
                if (_world!.Read<SimLife>(entities[i]).Frames != lives[i].Frames)
                    Interlocked.Increment(ref Mismatches);
            }
        }
    }

    /// <summary>Writes a component every other writer writes too, and notices when two of them are inside at once.</summary>
    private sealed class Writer(string name) : EcsSystem
    {
        public override string Name => name;

        public override Schedule Schedule => Schedule.Update;

        protected override void Describe(SystemAccess access) => access.Write<SimLife>();

        protected override void Execute(ChunkView chunk)
        {
            // Chunks of one system may run together; two systems may not. Count systems, not chunks.
            var first = Interlocked.Exchange(ref _inside, 1) == 0;
            if (first && Interlocked.Increment(ref s_active) > 1)
                Interlocked.Increment(ref s_overlaps);
            foreach (ref var life in chunk.Column<SimLife>())
                life.Frames++;
            Thread.SpinWait(200);
            if (first)
            {
                Interlocked.Decrement(ref s_active);
                Interlocked.Exchange(ref _inside, 0);
            }
        }

        private int _inside;
    }

    private sealed class Ordered(string name, string after) : EcsSystem
    {
        public override string Name => name;

        public override Schedule Schedule => Schedule.Update;

        protected override void Describe(SystemAccess access) => access.RunsAfter(after);

        protected override void Execute(ChunkView chunk)
        {
        }
    }

    private sealed class Idle : EcsSystem
    {
        public override string Name => "idle";

        public override Schedule Schedule => Schedule.PostUpdate;

        protected override void Describe(SystemAccess access) => access.WholeWorld();

        protected override void Execute(ChunkView chunk) => _ = World.EntityCount;
    }

    private sealed class Greedy : EcsSystem
    {
        public override string Name => "greedy";

        public override Schedule Schedule => Schedule.Update;

        protected override void Describe(SystemAccess access) => access.WholeWorld().Write<SimLife>();

        protected override void Execute(ChunkView chunk)
        {
        }
    }

    private sealed class Failing : EcsSystem
    {
        public override string Name => "failing";

        public override Schedule Schedule => Schedule.Update;

        protected override void Describe(SystemAccess access) => access.Write<SimLife>();

        protected override void Execute(ChunkView chunk) => throw new FormatException("broken system");
    }
}

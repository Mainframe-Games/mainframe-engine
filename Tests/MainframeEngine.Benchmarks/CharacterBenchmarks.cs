using System.Numerics;
using BenchmarkDotNet.Attributes;
using MainframeEngine.Ecs;

namespace MainframeEngine.Benchmarks;

/// <summary>
/// A frame with one physics step in which 1 000 characters (#372, #373) walk over a floor, together on the job workers.
/// </summary>
[MemoryDiagnoser]
public partial class CharacterBenchmarks
{
    private const int Characters = 1000;

    private readonly GameTime _step = new() { DeltaTime = 1f / 60f, FrameCount = 1 };
    private SceneTree _entities = null!;
    private SceneTree _entities2D = null!;

    [GlobalSetup]
    public void Setup()
    {
        var capsule = new CapsuleShape3D { Radius = 0.3f, Height = 1.8f };
        _entities = NewTree();
        AddSystems(_entities.Schedules);
        for (var i = 0; i < Characters; i++)
        {
            var entity = _entities.World.Spawn(new LocalTransform(PlaceOf(i)), default(GlobalTransform), new Body3D(BodyMode.Kinematic), new Collider3D(capsule));
            _entities.World.Add(entity, default(BodyVelocity3D));
            _entities.World.Add(entity, new Character3D());
        }

        var capsule2D = new CapsuleShape2D { Radius = 20f, Height = 80f };
        _entities2D = NewTree2D();
        AddSystems(_entities2D.Schedules);
        for (var i = 0; i < Characters; i++)
        {
            var place = new Vector2(i * 200f - 100_000f, -50f);
            var entity = _entities2D.World.Spawn(new LocalTransform2D(place), default(GlobalTransform2D), new Body2D(BodyMode.Kinematic), new Collider2D(capsule2D));
            _entities2D.World.Add(entity, new BodyVelocity2D(Pace));
            _entities2D.World.Add(entity, new Character2D());
        }

        for (var i = 0; i < 60; i++)
        {
            _entities.Tick(_step);
            _entities2D.Tick(_step);
        }
    }

    private static Vector3 PlaceOf(int i) => new(i % 32 * 4f - 62f, 1f, i / 32 * 4f - 62f);

    private static SceneTree NewTree()
    {
        var servers = new ServerRegistry();
        servers.Register(new PhysicsServer3D(new PhysicsSettings3D()));
        var tree = new SceneTree(servers);
        tree.World.Spawn(new LocalTransform(new Vector3(0, -0.5f, 0)), new Body3D(BodyMode.Static), new Collider3D(new BoxShape3D { Size = new Vector3(400, 1, 400) }));
        return tree;
    }

    private static readonly Vector2 Pace = new(0.1f, 0f); // px/s: they walk, and stay apart however long it runs

    private static SceneTree NewTree2D()
    {
        var servers = new ServerRegistry();
        servers.Register(new PhysicsServer2D());
        var tree = new SceneTree(servers);
        tree.World.Spawn(new LocalTransform2D(new Vector2(0, 50)), new Body2D(BodyMode.Static), new Collider2D(new RectangleShape2D { Size = new Vector2(300_000, 100) }));
        return tree;
    }

    // Round in small circles: nobody leaves the floor or meets another.
    private static Vector3 WalkAt(float time, float down) => new(MathF.Cos(time) * 1.5f, down, MathF.Sin(time) * 1.5f);

    [Benchmark]
    public void Walk1kCharacterEntities() => _entities.Tick(_step);

    /// <summary>1 000 characters in 2D (#373).</summary>
    [Benchmark]
    public void Walk1kCharacterEntities2D() => _entities2D.Tick(_step);

    [System(Schedule.FixedUpdate)]
    [With(typeof(Character2D))]
    private static void Steer2D(ref BodyVelocity2D velocity, Res<ScheduleTime> time) =>
        velocity.Linear = new Vector2(Pace.X, velocity.Linear.Y + 980f * (float)time.Value.Delta);

    [System(Schedule.FixedUpdate)]
    [With(typeof(Character3D))]
    private static void Steer(ref BodyVelocity3D velocity, Res<ScheduleTime> time)
    {
        // It turns by the same angle every step from the way it went last.
        var angle = MathF.Atan2(velocity.Linear.Z, velocity.Linear.X) + (float)time.Value.Delta;
        velocity.Linear = WalkAt(angle, velocity.Linear.Y - 9.81f * (float)time.Value.Delta);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        foreach (var tree in new[] { _entities, _entities2D })
        {
            tree.Shutdown();
            tree.Servers.Dispose();
        }
    }
}

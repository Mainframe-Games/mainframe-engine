using System.Numerics;
using BenchmarkDotNet.Attributes;
using MainframeEngine.Ecs;

namespace MainframeEngine.Benchmarks;

/// <summary>
/// A frame with one physics step in which 1 000 characters walk over a floor: as nodes that call <see cref="CharacterBody3D.MoveAndSlide"/> one after another,
/// and as entities (#372), which move together on the job workers.
/// </summary>
[MemoryDiagnoser]
public partial class CharacterBenchmarks
{
    private const int Characters = 1000;

    private readonly GameTime _step = new() { DeltaTime = 1f / 60f, FrameCount = 1 };
    private SceneTree _nodes = null!;
    private SceneTree _entities = null!;
    private SceneTree _nodes2D = null!;
    private SceneTree _entities2D = null!;

    [GlobalSetup]
    public void Setup()
    {
        var capsule = new CapsuleShape3D { Radius = 0.3f, Height = 1.8f };
        _nodes = NewTree();
        for (var i = 0; i < Characters; i++)
        {
            var walker = new Walker { Position = PlaceOf(i) };
            walker.AddChild(new CollisionShape3D { Shape = capsule });
            _nodes.CurrentScene!.AddChild(walker);
        }

        _entities = NewTree();
        AddSystems(_entities.Schedules);
        for (var i = 0; i < Characters; i++)
        {
            var entity = _entities.World.Spawn(new LocalTransform(PlaceOf(i)), default(GlobalTransform), new Body3D(BodyMode.Kinematic), new Collider3D(capsule));
            _entities.World.Add(entity, default(BodyVelocity3D));
            _entities.World.Add(entity, new Character3D());
        }

        var capsule2D = new CapsuleShape2D { Radius = 20f, Height = 80f };
        _nodes2D = NewTree2D();
        _entities2D = NewTree2D();
        AddSystems(_entities2D.Schedules);
        for (var i = 0; i < Characters; i++)
        {
            var place = new Vector2(i * 200f - 100_000f, -50f);
            var walker = new Walker2D { Position = place };
            walker.AddChild(new CollisionShape2D { Shape = capsule2D });
            _nodes2D.CurrentScene!.AddChild(walker);
            var entity = _entities2D.World.Spawn(new LocalTransform2D(place), default(GlobalTransform2D), new Body2D(BodyMode.Kinematic), new Collider2D(capsule2D));
            _entities2D.World.Add(entity, new BodyVelocity2D(Pace));
            _entities2D.World.Add(entity, new Character2D());
        }

        for (var i = 0; i < 60; i++)
        {
            _nodes.Tick(_step);
            _entities.Tick(_step);
            _nodes2D.Tick(_step);
            _entities2D.Tick(_step);
        }
    }

    private static Vector3 PlaceOf(int i) => new(i % 32 * 4f - 62f, 1f, i / 32 * 4f - 62f);

    private static SceneTree NewTree()
    {
        var servers = new ServerRegistry();
        servers.Register(new PhysicsServer3D(new PhysicsSettings3D()));
        var tree = new SceneTree(servers);
        var scene = new Node3D { Name = "Crowd" };
        var floor = new StaticBody3D { Name = "Floor", Position = new Vector3(0, -0.5f, 0) };
        floor.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(400, 1, 400) } });
        scene.AddChild(floor);
        tree.ChangeScene(scene);
        return tree;
    }

    private static readonly Vector2 Pace = new(0.1f, 0f); // px/s: they walk, and stay apart however long it runs

    private static SceneTree NewTree2D()
    {
        var servers = new ServerRegistry();
        servers.Register(new PhysicsServer2D());
        var tree = new SceneTree(servers);
        var scene = new Node2D { Name = "Crowd" };
        var ground = new StaticBody2D { Name = "Ground", Position = new Vector2(0, 50) };
        ground.AddChild(new CollisionShape2D { Shape = new RectangleShape2D { Size = new Vector2(300_000, 100) } });
        scene.AddChild(ground);
        tree.ChangeScene(scene);
        return tree;
    }

    // Round in small circles: nobody leaves the floor or meets another.
    private static Vector3 WalkAt(float time, float down) => new(MathF.Cos(time) * 1.5f, down, MathF.Sin(time) * 1.5f);

    [Benchmark(Baseline = true)]
    public void Walk1kCharacterNodes() => _nodes.Tick(_step);

    [Benchmark]
    public void Walk1kCharacterEntities() => _entities.Tick(_step);

    /// <summary>1 000 characters in 2D that call <see cref="CharacterBody2D.MoveAndSlide"/>.</summary>
    [Benchmark]
    public void Walk1kCharacterNodes2D() => _nodes2D.Tick(_step);

    /// <summary>The same as entities (#373).</summary>
    [Benchmark]
    public void Walk1kCharacterEntities2D() => _entities2D.Tick(_step);

    [System(Schedule.FixedUpdate)]
    [With(typeof(Character2D))]
    private static void Steer2D(ref BodyVelocity2D velocity, Res<ScheduleTime> time) =>
        velocity.Linear = new Vector2(Pace.X, velocity.Linear.Y + 980f * time.Value.Delta);

    [System(Schedule.FixedUpdate)]
    [With(typeof(Character3D))]
    private static void Steer(ref BodyVelocity3D velocity, Res<ScheduleTime> time)
    {
        // It turns by the same angle every step from the way it went last.
        var angle = MathF.Atan2(velocity.Linear.Z, velocity.Linear.X) + time.Value.Delta;
        velocity.Linear = WalkAt(angle, velocity.Linear.Y - 9.81f * time.Value.Delta);
    }

    private sealed class Walker : CharacterBody3D
    {
        protected override void OnPhysicsProcess(float delta)
        {
            Velocity = WalkAt(MathF.Atan2(Velocity.Z, Velocity.X) + delta, Velocity.Y - 9.81f * delta);
            MoveAndSlide();
        }
    }

    private sealed class Walker2D : CharacterBody2D
    {
        protected override void OnPhysicsProcess(float delta)
        {
            Velocity = new Vector2(Pace.X, Velocity.Y + 980f * delta);
            MoveAndSlide();
        }
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        foreach (var tree in new[] { _nodes, _entities, _nodes2D, _entities2D })
        {
            tree.Shutdown();
            tree.Servers.Dispose();
        }
    }
}

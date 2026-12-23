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

        for (var i = 0; i < 60; i++)
        {
            _nodes.Tick(_step);
            _entities.Tick(_step);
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

    // Round in small circles: nobody leaves the floor or meets another.
    private static Vector3 WalkAt(float time, float down) => new(MathF.Cos(time) * 1.5f, down, MathF.Sin(time) * 1.5f);

    [Benchmark(Baseline = true)]
    public void Walk1kCharacterNodes() => _nodes.Tick(_step);

    [Benchmark]
    public void Walk1kCharacterEntities() => _entities.Tick(_step);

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

    [GlobalCleanup]
    public void Cleanup()
    {
        foreach (var tree in new[] { _nodes, _entities })
        {
            tree.Shutdown();
            tree.Servers.Dispose();
        }
    }
}

using System.Numerics;
using BenchmarkDotNet.Attributes;
using Jitter2;
using Jitter2.Collision.Shapes;
using Jitter2.Dynamics;
using Jitter2.LinearMath;
using JitterPool = Jitter2.Parallelization.ThreadPool;

namespace MainframeEngine.Benchmarks;

/// <summary>
/// Jitter2 and Jolt side by side (docs/proposals/jolt-physics.md, J0): the same bodies in both libraries, stepped with the engine's settings
/// on <see cref="Workers"/> workers beside the caller, without the engine's nodes on top. Jolt's step includes reading every awake pose.
/// Bodies never sleep. Goes when Jitter2 does.
/// </summary>
[MemoryDiagnoser]
[BenchmarkCategory(BenchmarkHost.ComparisonCategory)]
public class JoltComparisonBenchmarks : IDisposable
{
    private const float Delta = 1f / 60f;
    private const int Rays = 10_000;
    private const int TerrainCells = 512; // 524 288 triangles

    private World _jitter = null!;
    private JoltWorld _jolt = null!;
    private JobScheduler _jobs = null!;
    private JoltPose[] _poses = null!;
    private JoltRay[] _rays = null!;
    private JoltRayHit[] _hits = null!;
    private Vector3[] _vertices = null!;
    private int[] _indices = null!;

    /// <summary>Threads beside the caller; -1: one per core but one, as the engine sets it.</summary>
    [Params(-1, 3)]
    public int Workers { get; set; }

    private int WorkerCount => Workers < 0 ? Jobs.DefaultWorkerCount : Workers;

    /// <summary>1 000 awake boxes on a floor.</summary>
    [GlobalSetup(Targets = [nameof(Step1kBoxesJitter), nameof(Rays10kJitter)])]
    public void SetupBoxesJitter() => Warm(NewJitter(Boxes()));

    [GlobalSetup(Targets = [nameof(Step1kBoxesJolt), nameof(Rays10kJolt)])]
    public void SetupBoxesJolt() => Warm(NewJolt(Boxes()));

    /// <summary>10 000 boxes, balls, capsules and cylinders in a heap on a triangle mesh.</summary>
    [GlobalSetup(Target = nameof(Step10kPileJitter))]
    public void SetupPileJitter() => Warm(NewJitter(Pile()));

    [GlobalSetup(Target = nameof(Step10kPileJolt))]
    public void SetupPileJolt() => Warm(NewJolt(Pile()));

    /// <summary>A city: 100 000 static boxes and 5 000 awake ones between them.</summary>
    [GlobalSetup(Target = nameof(StepCityJitter))]
    public void SetupCityJitter() => Warm(NewJitter(City()));

    [GlobalSetup(Target = nameof(StepCityJolt))]
    public void SetupCityJolt() => Warm(NewJolt(City()));

    [GlobalSetup(Targets = [nameof(BuildTerrainJitter), nameof(BuildTerrainJolt)])]
    public void SetupTerrain() => (_vertices, _indices) = Ground(TerrainCells, 1f, static (x, z) => 4f * MathF.Sin(x * 0.05f) * MathF.Cos(z * 0.07f));

    [Benchmark]
    public void Step1kBoxesJitter() => _jitter.Step(Delta, WorkerCount > 0);

    [Benchmark]
    public int Step1kBoxesJolt() => StepJolt();

    [Benchmark]
    public void Step10kPileJitter() => _jitter.Step(Delta, WorkerCount > 0);

    [Benchmark]
    public int Step10kPileJolt() => StepJolt();

    [Benchmark]
    public void StepCityJitter() => _jitter.Step(Delta, WorkerCount > 0);

    [Benchmark]
    public int StepCityJolt() => StepJolt();

    /// <summary>10 000 vertical rays over the boxes, one after the other as the engine casts them today.</summary>
    [Benchmark]
    public int Rays10kJitter()
    {
        var hits = 0;
        foreach (ref readonly var ray in _rays.AsSpan())
        {
            if (_jitter.DynamicTree.RayCast(new JVector(ray.From.X, ray.From.Y, ray.From.Z), new JVector(ray.Along.X, ray.Along.Y, ray.Along.Z), 1f, null, null,
                    out _, out _, out _))
                hits++;
        }

        return hits;
    }

    /// <summary>The same rays in one call, split over the workers.</summary>
    [Benchmark]
    public uint Rays10kJolt()
    {
        _jolt.CastRays(_rays, _hits);
        return _hits[0].Body;
    }

    /// <summary>The collision of a terrain of 524 288 triangles, ready for the first step.</summary>
    [Benchmark]
    public int BuildTerrainJitter()
    {
        using var world = new World();
        AddMesh(world, _vertices, _indices);
        world.Step(Delta, WorkerCount > 0);
        return world.RigidBodies.Count;
    }

    [Benchmark]
    public int BuildTerrainJolt()
    {
        using var shape = JoltShape.Mesh(_vertices, _indices);
        using var world = new JoltWorld(new JoltWorldDesc(), _jobs ??= new JobScheduler(WorkerCount, "Jolt benchmark"));
        world.Add([new JoltBodyDesc { Shape = shape.Pointer }], new uint[1]);
        world.Step(Delta);
        return world.BodyCount;
    }

    [GlobalCleanup]
    public void Dispose()
    {
        _jitter?.Dispose();
        _jolt?.Dispose();
        _jobs?.Dispose();
        GC.SuppressFinalize(this);
    }

    private int StepJolt()
    {
        if (_jolt.Step(Delta) != JoltStepProblems.None)
            throw new InvalidOperationException("A buffer of the world is too small.");
        return _jolt.ReadActive(_poses);
    }

    // ── Scenes, once for both libraries ─────────────────────────────────────

    private enum Form
    {
        Ground,
        Box,
        Ball,
        Capsule,
        Cylinder,
    }

    private readonly record struct Item(Form Form, Vector3 Position, bool Moves, float Size = 1f);

    private static List<Item> Boxes()
    {
        var items = new List<Item> { new(Form.Ground, default, false) };
        for (var i = 0; i < 1000; i++)
            items.Add(new Item(Form.Box, new Vector3(i % 40 * 1.5f - 30, 0.5f, i / 40 * 1.5f - 18), true));
        return items;
    }

    private static List<Item> Pile()
    {
        var items = new List<Item> { new(Form.Ground, default, false) };
        for (var i = 0; i < 10_000; i++)
            items.Add(new Item(Form.Box + i % 4, new Vector3(i % 40 * 1.3f - 26 + i / 1600 * 0.2f, 0.6f + i / 1600 * 1.3f, i / 40 % 40 * 1.3f - 26), true));
        return items;
    }

    private static List<Item> City()
    {
        var items = new List<Item> { new(Form.Ground, default, false) };
        for (var i = 0; i < 100_000; i++)
            items.Add(new Item(Form.Box, new Vector3(i % 400 * 5f - 1000, 1.5f, i / 400 * 5f - 625), false, 3f));
        for (var i = 0; i < 5000; i++)
            items.Add(new Item(Form.Box, new Vector3(i % 100 * 5f - 247.5f, 0.5f, i / 100 * 5f - 122.5f), true));
        return items;
    }

    /// <summary>Triangles on the XZ plane around the origin, <paramref name="cells"/> squares of <paramref name="size"/> metres a side.</summary>
    private static (Vector3[] Vertices, int[] Indices) Ground(int cells, float size, Func<float, float, float> height)
    {
        var vertices = new Vector3[(cells + 1) * (cells + 1)];
        for (var i = 0; i < vertices.Length; i++)
        {
            var x = (i % (cells + 1) - cells * 0.5f) * size;
            var z = (i / (cells + 1) - cells * 0.5f) * size;
            vertices[i] = new Vector3(x, height(x, z), z);
        }

        var indices = new int[cells * cells * 6];
        for (var i = 0; i < cells * cells; i++)
        {
            var corner = i / cells * (cells + 1) + i % cells;
            ReadOnlySpan<int> square = [corner, corner + cells + 1, corner + 1, corner + 1, corner + cells + 1, corner + cells + 2];
            square.CopyTo(indices.AsSpan(i * 6));
        }

        return (vertices, indices);
    }

    private World NewJitter(List<Item> items)
    {
        JitterPool.Instance.ChangeThreadCount(WorkerCount + 1);
        _jitter = new World { SolverIterations = (6, 4), AllowDeactivation = false };
        foreach (var item in items)
        {
            if (item.Form == Form.Ground)
            {
                var (vertices, indices) = Ground(20, 110f, static (_, _) => 0f);
                AddMesh(_jitter, vertices, indices);
                continue;
            }

            var body = _jitter.CreateRigidBody();
            body.Position = new JVector(item.Position.X, item.Position.Y, item.Position.Z);
            body.AddShape(item.Form switch
            {
                Form.Box => new BoxShape(item.Size),
                Form.Ball => new SphereShape(0.5f),
                Form.Capsule => new CapsuleShape(0.3f, 0.6f),
                _ => new CylinderShape(1f, 0.4f),
            });
            body.Friction = 0.5f;
            if (!item.Moves)
                body.MotionType = MotionType.Static;
        }

        return _jitter;
    }

    private static void AddMesh(World world, Vector3[] vertices, int[] indices)
    {
        var triangles = new JTriangle[indices.Length / 3];
        for (var i = 0; i < triangles.Length; i++)
            triangles[i] = new JTriangle(Point(indices[i * 3]), Point(indices[i * 3 + 1]), Point(indices[i * 3 + 2]));
        var mesh = new TriangleMesh(triangles, ignoreDegenerated: true);
        var shapes = new List<RigidBodyShape>(mesh.Indices.Length);
        for (var i = 0; i < mesh.Indices.Length; i++)
            shapes.Add(new TriangleShape(mesh, i));
        var body = world.CreateRigidBody();
        body.AddShapes(shapes, MassInertiaUpdateMode.Preserve);
        body.MotionType = MotionType.Static;

        JVector Point(int index) => new(vertices[index].X, vertices[index].Y, vertices[index].Z);
    }

    private JoltWorld NewJolt(List<Item> items)
    {
        _jobs = new JobScheduler(WorkerCount, "Jolt benchmark");
        _jolt = new JoltWorld(new JoltWorldDesc { MaxBodies = 110_000, MaxBodyPairs = 262_144, MaxContacts = 131_072, TempBytes = 64u << 20 }, _jobs);
        var (vertices, indices) = Ground(20, 110f, static (_, _) => 0f);
        using var ground = JoltShape.Mesh(vertices, indices);
        using var box = JoltShape.Box(Vector3.One);
        using var building = JoltShape.Box(new Vector3(3f));
        using var ball = JoltShape.Sphere(0.5f);
        using var capsule = JoltShape.Capsule(1.2f, 0.3f);
        using var cylinder = JoltShape.Cylinder(1f, 0.4f);
        var bodies = new JoltBodyDesc[items.Count];
        for (var i = 0; i < bodies.Length; i++)
        {
            bodies[i] = new JoltBodyDesc
            {
                Shape = items[i].Form switch
                {
                    Form.Ground => ground.Pointer,
                    Form.Box => items[i].Size > 1f ? building.Pointer : box.Pointer,
                    Form.Ball => ball.Pointer,
                    Form.Capsule => capsule.Pointer,
                    _ => cylinder.Pointer,
                },
                Position = items[i].Position,
                Motion = items[i].Moves ? JoltMotion.Dynamic : JoltMotion.Static,
                Flags = JoltBodyFlags.None,
                Mass = items[i].Moves ? 1f : 0f,
            };
        }

        _jolt.Add(bodies, new uint[bodies.Length]);
        _poses = new JoltPose[bodies.Length];
        return _jolt;
    }

    private void Warm(World world)
    {
        NewRays();
        for (var i = 0; i < 180; i++)
            world.Step(Delta, WorkerCount > 0);
    }

    private void Warm(JoltWorld world)
    {
        NewRays();
        for (var i = 0; i < 180; i++)
            world.Step(Delta);
    }

    private void NewRays()
    {
        _rays = new JoltRay[Rays];
        _hits = new JoltRayHit[Rays];
        for (var i = 0; i < Rays; i++)
            _rays[i] = new JoltRay { From = new Vector3(i % 100 * 0.6f - 30, 5, i / 100 * 0.37f - 18), Along = new Vector3(0, -6, 0), Mask = 1 };
    }
}

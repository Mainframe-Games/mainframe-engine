using System.Diagnostics;
using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

// Median microseconds of one step of 1,000 awake boxes on a box floor, cases taken in turn so that drift hits all of them.
const int Bodies = 1000;
var rounds = args.Length > 0 ? int.Parse(args[0]) : 40;
var most = Jobs.DefaultWorkerCount;
const int Reps = 20;
var step = new GameTime { DeltaTime = 1f / 60f, FrameCount = 1 };
var jobs = Jobs.Shared;
var cases = new List<(string Name, Action Run)>();
static Vector3 At(int i) => new(i % 40 * 1.5f - 30, 0.5f, i / 40 * 1.5f - 18);

using var box = JoltShape.Box(Vector3.One, 0f);
using var floor = JoltShape.Box(new Vector3(200, 1, 200), 0f);
JoltWorld Raw()
{
    var world = new JoltWorld(new JoltWorldDesc { Gravity = new Vector3(0, -9.81f, 0), VelocitySteps = 10, PositionSteps = 2 }, jobs);
    var bodies = new JoltBodyDesc[Bodies + 1];
    bodies[0] = new JoltBodyDesc { Shape = floor.Pointer, Position = new Vector3(0, -0.5f, 0), Motion = JoltMotion.Static };
    for (var i = 0; i < Bodies; i++)
        bodies[i + 1] = new JoltBodyDesc { Shape = box.Pointer, Position = At(i), Motion = JoltMotion.Dynamic, Flags = JoltBodyFlags.None, Mass = 1f };
    world.Add(bodies, new uint[bodies.Length]);
    world.Optimize();
    for (var i = 0; i < 180; i++) world.Step(1f / 60f);
    return world;
}
var raw = Raw();
var poses = new JoltPose[Bodies + 1];
foreach (var w in Enumerable.Range(0, most + 1))
    cases.Add(($"native step, {w} workers", () => raw.Step(1f / 60f, 1, w)));
cases.Add(("read poses", () => raw.ReadActive(poses)));

SceneTree Tree(bool entities, int workers)
{
    var servers = new ServerRegistry();
    servers.Register(new PhysicsServer3D(new PhysicsSettings3D { MaxWorkers = workers }));
    var tree = new SceneTree(servers);
    var cube = new BoxShape3D();
    var big = new BoxShape3D { Size = new Vector3(200, 1, 200) };
    if (entities)
    {
        void Spawn(Vector3 p, Body3D b, Shape3D s) => tree.World.Add(tree.World.Spawn(new LocalTransform(p), default(GlobalTransform), b, new Collider3D(s)), default(BodyVelocity3D));
        Spawn(new Vector3(0, -0.5f, 0), new Body3D(BodyMode.Static), big);
        for (var i = 0; i < Bodies; i++) Spawn(At(i), new Body3D(1f) { CanSleep = false }, cube);
    }
    else
    {
        var scene = new Node3D();
        var ground = new StaticBody3D { Position = new Vector3(0, -0.5f, 0) };
        ground.AddChild(new CollisionShape3D { Shape = big });
        scene.AddChild(ground);
        for (var i = 0; i < Bodies; i++)
        {
            var body = new RigidBody3D { Position = At(i), CanSleep = false };
            body.AddChild(new CollisionShape3D { Shape = cube });
            scene.AddChild(body);
        }
        tree.ChangeScene(scene);
    }
    for (var i = 0; i < 180; i++) tree.Tick(step);
    return tree;
}
foreach (var w in new[] { 0, 3 })
{
    var nodes = Tree(false, w); var entities = Tree(true, w);
    cases.Add(($"tick of nodes, at most {w} workers", () => nodes.Tick(step)));
    cases.Add(($"tick of entities, at most {w} workers", () => entities.Tick(step)));
}

var times = cases.Select(_ => new double[rounds]).ToArray();
for (var r = -10; r < rounds; r++)
    for (var k = 0; k < cases.Count; k++)
    {
        var c = (k + r + 10) % cases.Count;
        var t = Stopwatch.GetTimestamp();
        for (var i = 0; i < Reps; i++) cases[c].Run();
        if (r >= 0) times[c][r] = Stopwatch.GetElapsedTime(t).TotalMicroseconds / Reps;
    }
Console.WriteLine($"{most} workers, median and lowest quarter, us");
for (var c = 0; c < cases.Count; c++)
{
    Array.Sort(times[c]);
    Console.WriteLine($"{cases[c].Name,-40} {times[c][rounds / 2],8:0.0} {times[c][rounds / 4],8:0.0}");
}

// How long after Schedule each of n chunks starts on a worker; the caller spins, as it does natively in a step.
foreach (var n in new[] { 1, 3, most })
{
    var late = new Late { At = new long[n] };
    var all = Enumerable.Range(0, n).Select(_ => new List<double>()).ToArray();
    var schedule = new List<double>();
    for (var r = 0; r < 1000; r++)
    {
        Array.Clear(late.At);
        late.Count = 0;
        Thread.SpinWait(20000 / 10);
        var t = Stopwatch.GetTimestamp();
        var handle = jobs.Schedule(n, late, default, default);
        schedule.Add(Stopwatch.GetElapsedTime(t).TotalMicroseconds);
        while (Volatile.Read(ref late.Count) < n) Thread.SpinWait(10);
        handle.Complete();
        Array.Sort(late.At);
        for (var i = 0; i < n; i++) all[i].Add((late.At[i] - t) * 1e6 / Stopwatch.Frequency);
    }
    static double Mid(List<double> l) { l.Sort(); return l[l.Count / 2]; }
    Console.WriteLine($"wake {n}: schedule call {Mid(schedule):0.0}, chunks start after {string.Join(", ", all.Select(l => Mid(l).ToString("0.0")))} us");
}
sealed class Late : IJobChunk
{
    public long[] At = [];
    public int Count;
    public void Execute(int chunk, int thread) { At[chunk] = Stopwatch.GetTimestamp(); Interlocked.Increment(ref Count); }
}

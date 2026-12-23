using System.Numerics;
using BenchmarkDotNet.Attributes;

namespace MainframeEngine.Benchmarks;

/// <summary>
/// Procedural locomotion (G1g.1, docs/animation/animation.md#procedural-locomotion-g1g): one frame (one physics step) of 1,
/// 100 and 1 000 skeleton characters walking a square, each a capsule <see cref="CharacterBody3D"/> the node drives, two
/// ground probes a foot, the gait and the pose written to an 18-bone Mixamo-named skeleton. Physics (single-threaded
/// Jitter2, the capsules' MoveAndSlide) is in the frame: the node's share is the difference to a crowd without it.
/// <see cref="UseJobs"/> (G1g.2d): the pose maths on the shared job workers, or every walker on the main thread. No
/// camera, so every walker is at full detail.
/// </summary>
[MemoryDiagnoser]
public class ProceduralLocomotionBenchmarks
{
    private SceneTree _tree = null!;
    private ProceduralLocomotion3D[] _walkers = [];
    private int _frame;
    private readonly GameTime _step = new() { DeltaTime = 1f / 60f, FrameCount = 1 };

    [Params(1, 100, 1000)]
    public int Characters { get; set; }

    [Params(false, true)]
    public bool UseJobs { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var servers = new ServerRegistry();
        servers.Register(new PhysicsServer3D(new PhysicsSettings3D { MultiThreaded = false }));
        _tree = new SceneTree(servers);
        var scene = new Node3D { Name = "Crowd" };
        var floor = new StaticBody3D { Name = "Floor", Position = new Vector3(0, -0.5f, 0) };
        floor.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(200, 1, 200) } });
        scene.AddChild(floor);
        _walkers = new ProceduralLocomotion3D[Characters];
        for (var i = 0; i < Characters; i++)
        {
            var body = new Walker { Name = $"Walker{i}", Position = new Vector3(i % 32 * 4f - 62f, 0, i / 32 * 4f - 62f) };
            body.AddChild(new CollisionShape3D { Position = new Vector3(0, 0.9f, 0), Shape = new CapsuleShape3D { Radius = 0.3f, Height = 1.8f } });
            body.AddChild(Humanoid());
            var legs = new ProceduralLocomotion3D { Name = "Locomotion", Skeleton = "../Skeleton", UseJobs = UseJobs };
            body.AddChild(legs);
            scene.AddChild(body);
            _walkers[i] = legs;
        }

        _tree.ChangeScene(scene);
        for (var i = 0; i < 240; i++)
            Frame();
    }

    /// <summary>One frame: the crowd turns a corner of its square every two seconds.</summary>
    [Benchmark]
    public void Frame()
    {
        if (_frame++ % 120 == 0)
        {
            var angle = _frame / 120 % 4 * MathF.PI / 2f;
            var direction = new Vector3(MathF.Sin(angle), 0, MathF.Cos(angle));
            foreach (var walker in _walkers)
                walker.SetDirection(direction);
        }

        _tree.Tick(_step);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _tree.Shutdown();
        _tree.Servers.Dispose();
    }

    // Hips, three spine bones, neck, head; per side shoulder, upper and lower arm, hand, upper and lower leg, foot, toes.
    internal static Skeleton3D Humanoid()
    {
        var skeleton = new Skeleton3D { Name = "Skeleton" };
        var at = new Dictionary<int, Vector3>();
        int Bone(string name, int parent, Vector3 position)
        {
            var origin = parent < 0 ? position : position - at[parent];
            var index = skeleton.AddBone("mixamorig:" + name, parent, Transform3D.FromTrs(origin, Quaternion.Identity, Vector3.One));
            at[index] = position;
            return index;
        }

        var hips = Bone("Hips", -1, new Vector3(0, 1f, 0));
        var spine = Bone("Spine", hips, new Vector3(0, 1.1f, 0));
        var chest = Bone("Spine1", spine, new Vector3(0, 1.25f, 0));
        var upper = Bone("Spine2", chest, new Vector3(0, 1.4f, 0));
        var neck = Bone("Neck", upper, new Vector3(0, 1.55f, 0));
        Bone("Head", neck, new Vector3(0, 1.65f, 0));
        foreach (var (side, x) in new[] { ("Left", 1f), ("Right", -1f) })
        {
            var shoulder = Bone(side + "Shoulder", upper, new Vector3(0.06f * x, 1.48f, 0));
            var arm = Bone(side + "Arm", shoulder, new Vector3(0.18f * x, 1.48f, 0));
            var forearm = Bone(side + "ForeArm", arm, new Vector3(0.45f * x, 1.48f, 0));
            Bone(side + "Hand", forearm, new Vector3(0.7f * x, 1.48f, 0));
            var thigh = Bone(side + "UpLeg", hips, new Vector3(0.1f * x, 0.95f, 0));
            var shin = Bone(side + "Leg", thigh, new Vector3(0.1f * x, 0.52f, 0));
            var foot = Bone(side + "Foot", shin, new Vector3(0.1f * x, 0.1f, 0));
            Bone(side + "ToeBase", foot, new Vector3(0.1f * x, 0.03f, 0.12f));
        }

        skeleton.ResetBonePoses();
        return skeleton;
    }

    // Gravity and the node's commanded velocity, moved and slid every physics step.
    private sealed class Walker : CharacterBody3D
    {
        protected override void OnPhysicsProcess(float delta)
        {
            var velocity = Velocity;
            velocity.Y -= 9.81f * delta;
            Velocity = velocity;
            MoveAndSlide();
        }
    }
}

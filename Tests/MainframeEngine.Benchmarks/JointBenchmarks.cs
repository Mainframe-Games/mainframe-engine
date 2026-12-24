using System.Numerics;
using BenchmarkDotNet.Attributes;
using MainframeEngine.Ecs;

namespace MainframeEngine.Benchmarks;

/// <summary>
/// Joints at scale (G9, ADR 0211/0212): one fixed step of a 100-link pinned chain swinging from the world, the same chain
/// on <see cref="Generic6DofJoint3D"/>s acting as pins (G9.10b, ADR 0234: linear axes locked, angular axes free), and one
/// of 50 simulating ragdolls of 11 parts each (cone-twist and hinge joints) lying on a floor, and 20 skeleton characters
/// (11 bones, 10 physical bones) simulated passive against active (G9.10c: local drives, pelvis and head holds; two
/// substeps, as active ragdolls want). On one
/// thread but for the 200, through the scene tree; bodies never sleep.
/// </summary>
[MemoryDiagnoser]
public class JointBenchmarks : IDisposable
{
    private SceneTree _chain = null!;
    private SceneTree _sixDofChain = null!;
    private SceneTree _ragdolls = null!;
    private SceneTree _passiveCharacters = null!;
    private SceneTree _activeCharacters = null!;
    private SceneTree _activeCrowd = null!;
    private readonly GameTime _step = new() { DeltaTime = 1f / 60f, FrameCount = 1 };

    [GlobalSetup]
    public void Setup()
    {
        _chain = NewTree();
        _chain.ChangeScene(Chain(static () => new PinJoint3D()));
        _sixDofChain = NewTree();
        _sixDofChain.ChangeScene(Chain(static () => new Generic6DofJoint3D
        {
            AngularXMode = JointAxisMode.Free,
            AngularYMode = JointAxisMode.Free,
            AngularZMode = JointAxisMode.Free,
        }));

        _ragdolls = NewTree();
        AddFloor(_ragdolls.World);
        for (var i = 0; i < 50; i++)
            AddMannequin(_ragdolls.World, new Vector3(i % 10 * 3f - 15, 0, i / 10 * 3f - 7.5f));

        _passiveCharacters = Characters(active: false);
        _activeCharacters = Characters(active: true);
        _activeCrowd = Characters(active: true, count: 200, substeps: 1, workers: true);

        for (var i = 0; i < 120; i++)
        {
            _chain.Tick(_step);
            _sixDofChain.Tick(_step);
            _ragdolls.Tick(_step);
            _passiveCharacters.Tick(_step);
            _activeCharacters.Tick(_step);
            _activeCrowd.Tick(_step);
        }
    }

    // 20 skeleton characters on a floor, all their bones falling; active ones drive and hold their rest pose.
    private static SceneTree Characters(bool active, int count = 20, int substeps = 2, bool workers = false)
    {
        var tree = NewTree(substeps, workers);
        var world = tree.World;
        AddFloor(world);
        var rig = ResourceHandle.Of(Humanoid());
        var strength = active ? 1f : 0f;
        for (var i = 0; i < count; i++)
        {
            var character = world.Spawn(new LocalTransform(new Vector3(i % 20 * 3f - 28.5f, 0, i / 20 * 3f - 13.5f)), default(GlobalTransform), new Skeleton(rig),
                new Ragdoll { Simulated = true, DriveStrength = strength, HoldStrength = strength });
            foreach (var bone in Ragdoll.Build(world, character))
            {
                world.Get<Body3D>(bone).CanSleep = false;
                if (world.Read<RagdollBone>(bone).Bone == "Head")
                    world.Get<RagdollBone>(bone).HoldStrength = 1f;
            }
        }

        tree.Tick(new GameTime { DeltaTime = 1f / 60f, FrameCount = 1 });
        return tree;
    }

    private static void AddFloor(World world) =>
        world.Spawn(new LocalTransform(new Vector3(0, -0.5f, 0)), default(GlobalTransform), new Body3D(BodyMode.Static), new Collider3D(new BoxShape3D { Size = new Vector3(200, 1, 200) }));

    // Pelvis → spine → chest → head, chest → upper → lower arms, pelvis → upper → lower legs (feet and hands as leaves).
    private static Rig Humanoid()
    {
        var (names, parents, rests) = (new List<string>(), new List<int>(), new List<Transform3D>());
        int Bone(string name, int parent, Transform3D rest)
        {
            names.Add(name);
            parents.Add(parent);
            rests.Add(rest);
            return names.Count - 1;
        }

        static Transform3D Offset(float x, float y) => Transform3D.FromTrs(new Vector3(x, y, 0), Quaternion.Identity, Vector3.One);
        var pelvis = Bone("Hips", -1, Offset(0, 1f));
        var spine = Bone("Spine", pelvis, Offset(0, 0.2f));
        var chest = Bone("Chest", spine, Offset(0, 0.25f));
        var head = Bone("Head", chest, Offset(0, 0.3f));
        Bone("HeadTop", head, Offset(0, 0.25f));
        for (var side = -1; side <= 1; side += 2)
        {
            var upperArm = Bone("UpperArm" + side, chest, Offset(side * 0.2f, 0.2f));
            var lowerArm = Bone("LowerArm" + side, upperArm, Offset(0, -0.3f));
            Bone("Hand" + side, lowerArm, Offset(0, -0.28f));
            var upperLeg = Bone("UpperLeg" + side, pelvis, Offset(side * 0.1f, -0.05f));
            var lowerLeg = Bone("LowerLeg" + side, upperLeg, Offset(0, -0.45f));
            Bone("Foot" + side, lowerLeg, Offset(0, -0.45f));
        }

        return new Rig { BoneNames = [.. names], BoneParents = [.. parents], BoneRests = [.. rests] };
    }

    // 100 links swinging from the world, joined by what newJoint makes. They pass through each other: a chain that hits itself after a
    // thousand steps or so measures contacts, not joints.
    private static Node3D Chain(Func<Joint3D> newJoint)
    {
        var chain = new Node3D { Name = "Chain" };
        var link = new SphereShape3D { Radius = 0.1f };
        for (var i = 0; i < 100; i++)
        {
            var body = new RigidBody3D
            {
                Name = $"Link{i}",
                Position = new Vector3((i + 1) * 0.3f, 40, 0),
                CanSleep = false,
                CollisionLayer = 0,
                CollisionMask = 0,
            };
            body.AddChild(new CollisionShape3D { Shape = link });
            chain.AddChild(body);
            var joint = newJoint();
            joint.Name = $"Joint{i}";
            joint.Position = new Vector3(i * 0.3f + (i == 0 ? 0 : 0.15f), 40, 0);
            joint.NodeA = i == 0 ? default(NodePath) : $"../Link{i - 1}";
            joint.NodeB = $"../Link{i}";
            chain.AddChild(joint);
        }

        return chain;
    }

    /// <summary>One frame with one physics step: a 100-link chain of pins.</summary>
    [Benchmark]
    public void StepChain100Pins() => _chain.Tick(_step);

    /// <summary>One frame with one physics step: the same chain on 6-DOF joints acting as pins.</summary>
    [Benchmark]
    public void StepChain100SixDof() => _sixDofChain.Tick(_step);

    /// <summary>One frame with one physics step: 50 simulating ragdolls of 11 parts (500 joints).</summary>
    [Benchmark]
    public void Step50Ragdolls() => _ragdolls.Tick(_step);

    /// <summary>One frame with one physics step (two substeps): 20 passive skeleton ragdolls.</summary>
    [Benchmark]
    public void Step20PassiveCharacters() => _passiveCharacters.Tick(_step);

    /// <summary>The same 20 characters active: local drives on every bone, pelvis and head holds.</summary>
    [Benchmark]
    public void Step20ActiveCharacters() => _activeCharacters.Tick(_step);

    /// <summary>200 of them on all workers (#396; goal 2 ms). One substep, which is enough on Jolt.</summary>
    [Benchmark]
    public void Step200ActiveCharacters() => _activeCrowd.Tick(_step);

    // Pelvis, chest, head, upper and lower arms and legs: 11 capsules, 10 joints. The parts touch the floor, not each other.
    private static void AddMannequin(World world, Vector3 at)
    {
        Entity Part(Vector3 position, float radius, float height) =>
            world.Spawn(new LocalTransform(at + position), default(GlobalTransform),
                new Body3D(BodyMode.Dynamic) { CanSleep = false, Layer = CollisionLayers.Layer(2), Mask = CollisionLayers.Layer(1) },
                new Collider3D(new CapsuleShape3D { Radius = radius, Height = height }), default(BodyVelocity3D));

        void Cone(Vector3 position, Entity a, Entity b) =>
            world.Spawn(new LocalTransform(at + position, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2), Vector3.One), default(GlobalTransform), new BodyJoint3D(a, b, JointKind3D.Cone));

        void Hinge(Vector3 position, Entity a, Entity b, float lower, float upper) =>
            world.Spawn(new LocalTransform(at + position), default(GlobalTransform),
                new BodyJoint3D(a, b, JointKind3D.Hinge) { Axis = JointAxis.Between(float.DegreesToRadians(lower), float.DegreesToRadians(upper)) });

        var pelvis = Part(new Vector3(0, 1.0f, 0), 0.15f, 0.35f);
        var chest = Part(new Vector3(0, 1.4f, 0), 0.17f, 0.45f);
        Cone(new Vector3(0, 1.18f, 0), pelvis, chest);
        Cone(new Vector3(0, 1.65f, 0), chest, Part(new Vector3(0, 1.8f, 0), 0.12f, 0.24f));
        for (var side = -1; side <= 1; side += 2)
        {
            var upperArm = Part(new Vector3(side * 0.3f, 1.45f, 0), 0.06f, 0.3f);
            var upperLeg = Part(new Vector3(side * 0.1f, 0.65f, 0), 0.08f, 0.4f);
            Cone(new Vector3(side * 0.3f, 1.6f, 0), chest, upperArm);
            Hinge(new Vector3(side * 0.3f, 1.3f, 0), upperArm, Part(new Vector3(side * 0.3f, 1.15f, 0), 0.05f, 0.3f), 0f, 140f);
            Cone(new Vector3(side * 0.1f, 0.85f, 0), pelvis, upperLeg);
            Hinge(new Vector3(side * 0.1f, 0.45f, 0), upperLeg, Part(new Vector3(side * 0.1f, 0.25f, 0), 0.07f, 0.4f), -140f, 0f);
        }
    }

    private static SceneTree NewTree(int substeps = 1, bool workers = false)
    {
        var servers = new ServerRegistry();
        servers.Register(new PhysicsServer3D(new PhysicsSettings3D { MaxWorkers = workers ? int.MaxValue : 0, SubstepCount = substeps }));
        return new SceneTree(servers);
    }

    [GlobalCleanup]
    public void Dispose()
    {
        _chain?.Shutdown();
        _chain?.Servers.Dispose();
        _activeCrowd?.Shutdown();
        _activeCrowd?.Servers.Dispose();
        _sixDofChain?.Shutdown();
        _sixDofChain?.Servers.Dispose();
        _passiveCharacters?.Shutdown();
        _passiveCharacters?.Servers.Dispose();
        _activeCharacters?.Shutdown();
        _activeCharacters?.Servers.Dispose();
        _ragdolls?.Shutdown();
        _ragdolls?.Servers.Dispose();
        GC.SuppressFinalize(this);
    }
}

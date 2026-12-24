using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.RenderTests.Host;

namespace MainframeEngine.Tests.Physics;

/// <summary><see cref="Ragdoll"/> (ADR 0371): bones moved by bodies, without nodes and beside <see cref="PhysicalBoneSimulator3D"/>.</summary>
public sealed class EntityRagdollTests : IDisposable
{
    private readonly PhysicsHarness3D _h = new();

    public void Dispose() => _h.Dispose();

    private World World => _h.Tree.World;

    // As in ActiveRagdollTests: an arm along +X from (0, 2, 0), 0.5 m from bone to bone.
    private static Skeleton3D Arm(params string[] names)
    {
        var skeleton = new Skeleton3D { Name = "Skeleton", Position = new Vector3(0, 2, 0) };
        var parent = -1;
        foreach (var name in names)
            parent = skeleton.AddBone(name, parent, parent < 0 ? Transform3D.Identity : Transform3D.FromTrs(new Vector3(0.5f, 0, 0), Quaternion.Identity, Vector3.One));
        skeleton.ResetBonePoses();
        return skeleton;
    }

    private static Skeleton3D Arm() => Arm("Root", "A", "B", "C", "Tip");

    private (Entity Skeleton, Entity[] Bones) Spawn(Ragdoll ragdoll)
    {
        _h.AddFloor();
        var arm = Arm();
        var skeleton = World.Spawn(new LocalTransform(arm.Position), new Skeleton(ResourceHandle.Of(Rig.From(arm))), ragdoll);
        arm.Free();
        var bones = Ragdoll.Build(World, skeleton);
        _h.Run(2);
        return (skeleton, bones);
    }

    private SkeletonPose PoseOf(Entity skeleton) => World.Resource<Skeletons>().PoseOf(skeleton)!;

    private Vector3 PositionOf(Entity entity) => World.Read<LocalTransform>(entity).Translation;

    private float MaxDriveError(Entity[] bones) => float.RadiansToDegrees(bones.Max(bone => World.Read<RagdollBone>(bone).DriveError));

    [Fact]
    public void TheBodiesGoWhereTheClipsHaveTheBones()
    {
        var (skeleton, bones) = Spawn(new Ragdoll());
        Assert.Equal(4, bones.Length);
        Assert.All(bones, bone => Assert.Equal(BodyMode.Kinematic, World.Read<Body3D>(bone).Mode));
        Assert.InRange(Vector3.Distance(PositionOf(bones[1]), new Vector3(0.75f, 2, 0)), 0f, 1e-4f);

        PoseOf(skeleton).SetRotation(0, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2));
        _h.Run(2);
        Assert.InRange(Vector3.Distance(PositionOf(bones[1]), new Vector3(0, 2.75f, 0)), 0f, 1e-3f);

        World.Get<LocalTransform>(skeleton).Translation = new Vector3(3, 2, 0);
        _h.Run(2);
        Assert.InRange(Vector3.Distance(PositionOf(bones[1]), new Vector3(3, 2.75f, 0)), 0f, 1e-3f);
        Assert.True(_h.Query.RayCast(new Vector3(3, 2.75f, 5), new Vector3(3, 2.75f, -5), out var hit));
        Assert.Equal(bones[1], hit.Entity);
    }

    [Fact]
    public void ItFallsWithItsBonesTogetherAndGoesBackToTheClips()
    {
        var (skeleton, bones) = Spawn(new Ragdoll());
        World.Get<Ragdoll>(skeleton).Simulated = true;
        _h.RunSeconds(2f);
        Assert.All(bones, bone => Assert.InRange(PositionOf(bone).Y, 0f, 0.5f));
        var pose = PoseOf(skeleton);
        for (var bone = 1; bone < 4; bone++)
        {
            Assert.InRange(pose.GlobalOf(bone).Origin.Y + 2f, 0f, 0.5f);
            Assert.InRange(Vector3.Distance(pose.GlobalOf(bone).Origin, pose.GlobalOf(bone - 1).Origin), 0.47f, 0.53f);
        }

        World.Get<Ragdoll>(skeleton).Simulated = false;
        pose.Reset();
        _h.Run(2);
        Assert.InRange(Vector3.Distance(PositionOf(bones[1]), new Vector3(0.75f, 2, 0)), 0f, 1e-3f);
        Assert.Equal(0f, World.Read<RagdollBone>(bones[1]).HoldError);
    }

    [Fact]
    public void ItCanStartFallingAndMoving()
    {
        // The arm swings up, and is let go: it flies on.
        var (skeleton, bones) = Spawn(new Ragdoll());
        for (var i = 0; i < 10; i++)
        {
            World.Get<LocalTransform>(skeleton).Translation += new Vector3(0, 0.1f, 0); // 6 m/s
            _h.Run(1);
        }

        var before = PositionOf(bones[2]).Y;
        World.Get<Ragdoll>(skeleton).Simulated = true;
        _h.Run(10);
        Assert.InRange(PositionOf(bones[2]).Y - before, 0.6f, 1f);

        // And one that is there falling from the start begins at its bones.
        World.Get<Ragdoll>(skeleton).Simulated = true;
        var other = World.Spawn(new LocalTransform(new Vector3(0, 2, 5)), new Skeleton(World.Read<Skeleton>(skeleton).Rig), new Ragdoll { Simulated = true });
        var others = Ragdoll.Build(World, other);
        _h.Run(1);
        Assert.InRange(Vector3.Distance(PositionOf(others[1]), new Vector3(0.75f, 2, 5)), 0f, 0.01f);
    }

    [Fact]
    public void OneArmFallsWhileTheRestIsHeldToTheClips()
    {
        var (skeleton, bones) = Spawn(new Ragdoll());
        World.Get<RagdollBone>(bones[2]).Simulated = true;
        World.Get<RagdollBone>(bones[3]).Simulated = true;
        _h.RunSeconds(1f);
        Assert.InRange(Vector3.Distance(PositionOf(bones[1]), new Vector3(0.75f, 2, 0)), 0f, 1e-3f);
        Assert.True(PositionOf(bones[3]).Y < 1.8f, $"{PositionOf(bones[3])}");
        Assert.Equal(Quaternion.Identity, PoseOf(skeleton).GetRotation(1));
        Assert.NotEqual(Quaternion.Identity, PoseOf(skeleton).GetRotation(2));

        World.Get<Ragdoll>(skeleton).Influence = 0f;
        _h.Run(1);
        Assert.Equal(Quaternion.Identity, PoseOf(skeleton).GetRotation(2)); // the clips', though the bodies hang
    }

    [Fact]
    public void AHeldRootAndDrivesKeepTheArmOutAndWeakOnesLetItSag()
    {
        var (skeleton, bones) = Spawn(new Ragdoll { DriveStrength = 1f, HoldStrength = 1f });
        World.Get<Ragdoll>(skeleton).Simulated = true;
        _h.RunSeconds(2f);
        Assert.InRange(World.Read<RagdollBone>(bones[0]).HoldError, 0f, 0.05f);
        Assert.InRange(MaxDriveError(bones), 0.01f, 10f);

        World.Get<Ragdoll>(skeleton).DriveMaxTorque = 1f;
        _h.RunSeconds(2f);
        Assert.True(MaxDriveError(bones) > 30f, $"{MaxDriveError(bones)}°");

        World.Get<Ragdoll>(skeleton).HoldStrength = 0f;
        _h.RunSeconds(2f);
        Assert.True(World.Read<RagdollBone>(bones[0]).HoldError > 0.3f);
    }

    [Fact]
    public void ItGoesWithItsSkeleton()
    {
        var (skeleton, bones) = Spawn(new Ragdoll { Simulated = true, DriveStrength = 1f, HoldStrength = 1f });
        var objects = _h.Space.ObjectCount;
        World.Despawn(bones[2]); // a limb that comes off
        _h.Run(2);
        Assert.Equal(objects - 1, _h.Space.ObjectCount);

        World.Remove<RagdollBone>(bones[3]); // and one that is a body of its own from now on
        _h.Run(2);
        World.Despawn(skeleton);
        _h.Run(2);
        Assert.Equal([false, false, false, true], bones.Select(World.IsAlive));
        Assert.Equal(objects - 3, _h.Space.ObjectCount);
    }

    [Theory]
    [InlineData(0f, 0f)]
    [InlineData(1f, 1f)]
    [InlineData(0.6f, 0f)]
    public void ASceneOfNodesFallsTheSame(float drive, float hold)
    {
        using var other = new PhysicsHarness3D();
        other.AddFloor();
        _h.AddFloor();
        var node = Arm();
        var simulator = PhysicalBoneSimulator3D.Build(node);
        simulator.DriveStrength = drive;
        simulator.HoldStrength = hold;
        var elbow = simulator.GetNode<PhysicalBone3D>("Bone_B");
        elbow.JointType = PhysicalBoneJointType.Hinge;
        elbow.LowerAngleDegrees = -20f;
        elbow.UpperAngleDegrees = 100f;
        elbow.Mass = 2f;
        node.AddChild(simulator);

        var scene = NodeTwins.Convert(node, out var problems);
        Assert.Empty(problems);
        var entities = scene!.Spawn(World);
        other.Add(node);
        other.Run(2);
        _h.Run(2);
        var skeleton = entities["Skeleton"];
        simulator.PhysicalBonesStartSimulation();
        World.Get<Ragdoll>(skeleton).Simulated = true;

        for (var frame = 0; frame < 90; frame++)
        {
            other.Run(1);
            _h.Run(1);
            var pose = PoseOf(skeleton);
            for (var bone = 0; bone < 4; bone++)
                Assert.True(Vector3.Distance(node.GetBoneGlobalPose(bone).Origin, pose.GlobalOf(bone).Origin) < 2e-3f, $"frame {frame}, bone {bone}: {node.GetBoneGlobalPose(bone).Origin} and {pose.GlobalOf(bone).Origin}");
        }

        Assert.Equal(elbow.GetDriveErrorDegrees(), float.RadiansToDegrees(World.Read<RagdollBone>(entities["Bone_B"]).DriveError), 0.5f);
    }

    [Fact]
    public void StepsAndFramesAllocateNothing()
    {
        var (skeleton, bones) = Spawn(new Ragdoll { DriveStrength = 1f, HoldStrength = 1f });
        foreach (var bone in bones)
            World.Get<Body3D>(bone).CanSleep = false;
        World.Get<Ragdoll>(skeleton).Simulated = true;
        _h.Run(240);
        Assert.Equal(0, AllocationGate.SmallestWindow(() => _h.Run(120)));
    }
}

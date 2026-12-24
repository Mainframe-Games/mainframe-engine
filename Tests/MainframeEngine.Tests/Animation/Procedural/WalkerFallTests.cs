using System.Globalization;
using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Animation.Humanoid;
using MainframeEngine.Tests.Physics;

namespace MainframeEngine.Tests.Animation.Procedural;

/// <summary>Walkers with a <see cref="Ragdoll"/> (docs/animation/entities.md#walking): hits, falls and getting up, as <see cref="ProceduralReactionTests"/> has them for nodes.</summary>
public sealed class WalkerFallTests : IDisposable
{
    private const float Shove = 100f; // N·s
    private const float BigShove = 400f;

    private readonly PhysicsHarness3D _harness = new();
    private readonly Rig _rig;

    public WalkerFallTests()
    {
        var skeleton = SyntheticHumanoid.Build(RigFamily.Mixamo);
        _rig = Rig.From(skeleton);
        skeleton.Free();
        _harness.AddFloor(size: 200f);
        _harness.Tree.Schedules.Add(new Gravity.FallSystem());
    }

    private World World => _harness.Tree.World;

    private Walkers Walkers => World.Walkers;

    public void Dispose() => _harness.Dispose();

    // Like the character of the node tests: drives on, the chest held, the bodies on a layer the capsule does not touch.
    private (Entity Body, Entity Skeleton, Entity[] Bones) Character(Vector3 at, Walker? walker = null)
    {
        var body = World.Spawn(new LocalTransform(at), default(GlobalTransform),
            new Body3D(BodyMode.Kinematic) { Layer = CollisionLayers.Layer(3), Mask = CollisionLayers.Layer(1) },
            new Collider3D(new CapsuleShape3D { Radius = 0.3f, Height = 1.8f }, new Vector3(0f, 0.9f, 0f)), default(BodyVelocity3D));
        World.Add(body, new Character3D());
        var skeleton = World.Spawn(LocalTransform.Identity, default(GlobalTransform), new Parent(body), new MainframeEngine.Ecs.Skeleton(ResourceHandle.Of(_rig)),
            new Ragdoll { DriveStrength = 1f, HoldStrength = 1f });
        var bones = Ragdoll.Build(World, skeleton);
        foreach (var bone in bones)
        {
            ref var set = ref World.Get<Body3D>(bone);
            (set.Layer, set.Mask) = (CollisionLayers.Layer(2), CollisionLayers.Layer(1));
            if (World.Read<RagdollBone>(bone).Bone.Value.EndsWith("Spine2", StringComparison.Ordinal))
                World.Get<RagdollBone>(bone).HoldStrength = 0.5f;
        }

        World.Add(body, (walker ?? new Walker()) with { Skeleton = skeleton });
        return (body, skeleton, bones);
    }

    private Vector3 At(Entity entity) => World.Read<LocalTransform>(entity).Translation;

    private ref readonly Walker WalkerOf(Entity entity) => ref World.Read<Walker>(entity);

    private Vector3 JointOf(Entity entity, HumanoidBone bone)
    {
        var rig = Walkers.RigOf(entity)!;
        return rig.SpaceTransform.TransformPoint(rig.GetJointGlobalPose(rig.GetRigBone(bone)).Origin);
    }

    private bool ChestFacesDown(Entity entity)
    {
        var rig = Walkers.RigOf(entity)!;
        return (rig.SpaceTransform.Basis * rig.CurrentDirection(HumanoidBone.Chest, Vector3.UnitZ)).Y < 0f;
    }

    private static void AssertNoPop(LocomotionRecorder recorder, params string[] of)
    {
        var skeleton = SyntheticHumanoid.Build(RigFamily.Mixamo); // the checks play the clip on a node
        var rig = new HumanoidRig(skeleton, HumanoidMap.Detect(skeleton, null, out _));
        var report = AnimationChecks.Run(recorder.ToAnimation("clip"), rig, "Skeleton", new AnimationCheckOptions { Root = PoseRootMode.Motion });
        var spikes = report.Findings.Where(f => f.Check == "spike" && (of.Length == 0 || of.Any(o => f.Subject.Contains(o, StringComparison.Ordinal)))).ToList();
        skeleton.Free();
        Assert.True(spikes.Count == 0, string.Join("\n", spikes.Select(f => string.Create(CultureInfo.InvariantCulture, $"{f.Subject} {f.From:0.00}-{f.To:0.00}: {f.Message}"))));
    }

    [Fact]
    public void AHitMovesTheUpperBodyAndItComesBack()
    {
        var (body, skeleton, bones) = Character(Vector3.Zero);
        _harness.Run(60);
        var chest = bones.First(b => World.Read<RagdollBone>(b).Bone.Value.EndsWith("Spine2", StringComparison.Ordinal));
        var rest = At(chest) - At(bones[0]);
        Assert.True(Walkers.ApplyImpulse(chest, new Vector3(Shove, 0f, 0f), At(chest) - new Vector3(0.2f, 0f, 0f))); // or the entity with the walker
        var swing = 0f;
        for (var frame = 0; frame < 24; frame++)
        {
            _harness.Run(1);
            Assert.True(WalkerOf(body).IsReacting);
            swing = MathF.Max(swing, (At(chest) - At(bones[0]) - rest).X);
        }

        Assert.True(World.Read<RagdollBone>(chest).Simulated);
        Assert.False(World.Read<RagdollBone>(bones[0]).Simulated);
        Assert.False(World.Read<Ragdoll>(skeleton).Simulated);
        Assert.True(swing > 0.01f, $"the struck chest swung {swing:0.000} m with the hit");

        _harness.Run(33); // to just before the hand-back
        Assert.True(WalkerOf(body).IsReacting);
        var recorder = new LocomotionRecorder(Walkers.RigOf(body)!, "Skeleton");
        for (var frame = 0; frame < 60; frame++)
        {
            recorder.Capture(frame / 60f);
            _harness.Run(1);
        }

        Assert.False(WalkerOf(body).IsReacting);
        Assert.False(WalkerOf(body).IsDown);
        Assert.All(bones, bone => Assert.False(World.Read<RagdollBone>(bone).Simulated));
        AssertNoPop(recorder, "Spine", "Chest", "Neck", "Head", "Shoulder", "Arm", "Hand");
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void ABigShoveKnocksItDownAndItGetsUp(bool fromBehind, bool walking)
    {
        var (body, skeleton, _) = Character(new Vector3(2f, 0f, 1f), new Walker { Direction = walking ? Vector3.UnitZ : default });
        _harness.Run(walking ? 150 : 60);
        var standing = JointOf(body, HumanoidBone.Head).Y;
        var fell = World.ReadEvents<WalkerFell>();
        var got = World.ReadEvents<WalkerGotUp>();
        var push = fromBehind ? Vector3.UnitZ : -Vector3.UnitZ;
        Assert.True(Walkers.ApplyImpulse(body, push * BigShove, At(body) + new Vector3(0f, 1.35f, 0f) - push * 0.2f));
        _harness.Run(6);
        Assert.True(WalkerOf(body).IsDown);
        Assert.True(World.Read<Ragdoll>(skeleton).Simulated);
        Assert.Equal(body, Assert.Single(fell.Read().ToArray()).Entity);

        var recorder = new LocomotionRecorder(Walkers.RigOf(body)!, "Skeleton");
        var lyingFaceDown = false;
        var lowest = float.MaxValue;
        WalkerGotUp? up = null;
        for (var (frame, after) = (0, 0); frame < 720 && after < 60; frame++)
        {
            _harness.Run(1);
            if (WalkerOf(body) is { IsDown: true, IsGettingUp: false })
                (lyingFaceDown, lowest) = (ChestFacesDown(body), MathF.Min(lowest, JointOf(body, HumanoidBone.Hips).Y));
            if (WalkerOf(body).IsGettingUp || up is not null)
                recorder.Capture(frame / 60f);
            if (up is not null)
                after++;
            foreach (var e in got.Read())
            {
                up = e;
                for (var foot = Foot.Left; foot <= Foot.Right; foot++)
                    Assert.True(Walkers.TryGetFoot(body, foot, out _, out var planted) && planted);
                Assert.InRange(JointOf(body, HumanoidBone.Head).Y, 0.9f * standing, 1.1f * standing);
            }
        }

        Assert.True(lowest < 0.4f, $"its hips came down to {lowest:0.00} m");
        Assert.Equal(new WalkerGotUp(body, lyingFaceDown), up);
        if (!walking)
            Assert.Equal(fromBehind, lyingFaceDown);
        Assert.False(WalkerOf(body).IsDown);
        ref readonly var ragdoll = ref World.Read<Ragdoll>(skeleton);
        Assert.Equal((false, 1f, 1f), (ragdoll.Simulated, ragdoll.DriveStrength, ragdoll.HoldStrength));
        AssertNoPop(recorder);
    }

    [Fact]
    public void WithoutItsRagdollItOnlyStaggers()
    {
        var (body, skeleton, _) = Character(Vector3.Zero, new Walker { UsesRagdoll = false });
        _harness.Run(60);
        Walkers.ApplyImpulse(body, new Vector3(BigShove, 0f, 0f), new Vector3(0f, 1.35f, 0f));
        for (var frame = 0; frame < 60; frame++)
        {
            _harness.Run(1);
            Assert.False(WalkerOf(body).IsDown || WalkerOf(body).IsReacting || World.Read<Ragdoll>(skeleton).Simulated);
        }
    }

    [Fact]
    public void WhatLosesItsRagdollGetsUpAndWhatLosesItsWalkerStaysDown()
    {
        var (first, itsSkeleton, bones) = Character(Vector3.Zero);
        var (second, skeleton, others) = Character(new Vector3(5f, 0f, 0f));
        _harness.Run(60);
        foreach (var body in new[] { first, second })
            Walkers.ApplyImpulse(body, new Vector3(0f, 0f, BigShove), At(body) + new Vector3(0f, 1.35f, 0f));
        _harness.Run(60);
        Assert.True(WalkerOf(first).IsDown && WalkerOf(second).IsDown);
        World.Get<Walker>(first).UsesRagdoll = false;
        World.Remove<Walker>(second);
        _harness.Run(2);
        Assert.True(WalkerOf(first).IsGettingUp);
        Assert.False(World.Read<Ragdoll>(itsSkeleton).Simulated);
        _harness.Run(400);
        Assert.False(WalkerOf(first).IsDown);
        Assert.InRange(At(bones[0]).Y, 0.6f, 1.2f);
        Assert.True(World.Read<Ragdoll>(skeleton).Simulated);
        Assert.InRange(At(others[0]).Y, 0f, 0.4f);

        World.Get<Walker>(first).UsesRagdoll = true;
        _harness.Run(2);
        Walkers.ApplyImpulse(first, new Vector3(0f, 0f, BigShove), At(first) + new Vector3(0f, 1.35f, 0f));
        _harness.Run(30);
        World.Hierarchy.Despawn(first); // while it falls
        _harness.Run(5);
        Assert.All(bones, bone => Assert.False(World.IsAlive(bone)));
    }

    [Fact]
    public void FallsAllocateNothing()
    {
        var bodies = new Entity[4];
        for (var i = 0; i < bodies.Length; i++)
            bodies[i] = Character(new Vector3(i * 4f, 0f, 0f)).Body;
        _harness.Run(60);
        void Window()
        {
            foreach (var body in bodies)
                Walkers.ApplyImpulse(body, new Vector3(0f, 0f, BigShove), At(body) + new Vector3(0f, 1.35f, 0f));
            _harness.Run(480);
            foreach (var body in bodies)
                Assert.False(WalkerOf(body).IsDown);
        }

        Window();
        var allocated = AllocationGate.SmallestWindow(Window);
        Assert.True(allocated == 0, $"{allocated} B over a fall of {bodies.Length}");
    }
}

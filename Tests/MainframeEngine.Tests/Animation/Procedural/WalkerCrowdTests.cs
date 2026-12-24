using System.Globalization;
using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Animation.Humanoid;
using MainframeEngine.Tests.Animation.Matching;
using MainframeEngine.Tests.Physics;
using MainframeEngine.Tests.TestAssets;

namespace MainframeEngine.Tests.Animation.Procedural;

/// <summary>Crowds of <see cref="Walker"/>s: the same poses on any number of workers, the level of detail after the camera, 0 B.</summary>
public sealed class WalkerCrowdTests
{
    private static Entity Camera(GaitScene scene) => scene.World.Spawn(LocalTransform.Identity, default(GlobalTransform), new CameraView());

    // Characters with skeletons and robots, by turns.
    private static Entity[] Crowd(PhysicsHarness3D harness, int count, Func<int, Vector3> at, WalkerSettings settings, bool robots = true)
    {
        harness.AddFloor(size: 400f);
        harness.Tree.Schedules.Add(new Gravity.FallSystem());
        var world = harness.Tree.World;
        var skeleton = SyntheticHumanoid.Build(RigFamily.Mixamo);
        var rig = Rig.From(skeleton);
        skeleton.Free();
        settings.LegEnd = NodeRobot.LegEnd;
        var capsule = new CapsuleShape3D { Radius = 0.3f, Height = 1.8f };
        var crowd = new Entity[count];
        for (var i = 0; i < count; i++)
        {
            var body = world.Spawn(new LocalTransform(at(i)), default(GlobalTransform), new Body3D(BodyMode.Kinematic), new Collider3D(capsule, new Vector3(0f, 0.9f, 0f)), default(BodyVelocity3D));
            world.Add(body, new Character3D());
            var bones = Entity.Null;
            if (robots && i % 2 == 1)
                NodeRobot.Spawn(world, body, body);
            else
                bones = world.Spawn(LocalTransform.Identity, default(GlobalTransform), new Parent(body), new MainframeEngine.Ecs.Skeleton(ResourceHandle.Of(rig)));
            world.Add(body, new Walker(bones) { Settings = ResourceHandle.Of(settings) });
            crowd[i] = body;
        }

        return crowd;
    }

    // Every 150 frames: walk, run another way, walk a third, stop.
    private static void Steer(World world, Entity[] crowd, int frame)
    {
        if (frame % 150 != 0)
            return;
        var leg = frame / 150 % 4;
        for (var i = 0; i < crowd.Length; i++)
        {
            ref var walker = ref world.Get<Walker>(crowd[i]);
            var angle = (leg + (i % 4)) * MathF.PI / 2f;
            walker.Direction = leg == 3 ? Vector3.Zero : new Vector3(MathF.Sin(angle), 0f, MathF.Cos(angle));
            walker.Speed = leg == 1 ? 3.5f : 1.3f;
        }
    }

    private static Vector3 At(World world, Entity entity) => world.Read<LocalTransform>(entity).Translation;

    [Fact]
    public void AnyNumberOfWorkersWritesTheSamePoses()
    {
        var alone = Record(0);
        var together = Record(3);
        Assert.Equal(alone.Count, together.Count);
        for (var i = 0; i < alone.Count; i++)
            Assert.True(alone[i].Equals(together[i]), $"value {i} of {alone.Count}: {alone[i]} alone, {together[i]} on workers");
    }

    // Walking, turning, running, stopping, shoved, handing their arms over and looking at a point, over a kerb.
    private static List<Vector3> Record(int workers)
    {
        using var scheduler = new JobScheduler(workers, "Test job worker");
        using var harness = new PhysicsHarness3D();
        harness.AddStaticBox(new Vector3(0f, 0.1f, 8f), new Vector3(40f, 0.2f, 2f), name: "Kerb");
        var world = harness.Tree.World;
        world.Walkers.Scheduler = scheduler;
        var crowd = Crowd(harness, 12, i => new Vector3((i * 3f) - 16f, 0f, 0f), new WalkerSettings());
        var values = new List<Vector3>();
        for (var frame = 0; frame < 420; frame++)
        {
            for (var i = 0; i < crowd.Length; i++)
            {
                ref var walker = ref world.Get<Walker>(crowd[i]);
                if (frame == 30)
                    walker.Direction = Vector3.UnitZ;
                if (frame == 150)
                    (walker.Speed, walker.Direction) = (i % 3 == 0 ? 3.5f : 1.3f, new Vector3(i % 2 == 0 ? 1f : -1f, 0f, 1f));
                if (frame is 200 or 300 && i == 3)
                    walker.Parts = frame == 200 ? LocomotionParts.All & ~LocomotionParts.Arms : LocomotionParts.All;
                if (frame is 200 or 300 && i == 4)
                    (walker.LooksAt, walker.LookWeight) = (At(world, crowd[4]) + new Vector3(2f, 1.6f, 1f), frame == 200 ? 1f : 0f);
                if (frame == 300)
                    walker.Stop();
            }

            if (frame == 200)
                Assert.True(world.Walkers.ApplyImpulse(crowd[2], new Vector3(100f, 0f, 0f), At(world, crowd[2]) + new Vector3(-0.2f, 1.35f, 0f)));
            harness.Run(1);
            foreach (var entity in crowd)
            {
                if (world.Walkers.RigOf(entity) is not { } rig)
                    continue;
                for (var bone = 0; bone < rig.Pose.BoneCount; bone++)
                    values.Add(rig.Pose.GlobalOf(bone).Origin);
                values.Add(At(world, entity));
            }
        }

        foreach (var entity in crowd)
            Assert.True(At(world, entity).Z > 3f, $"{entity} did not walk");
        Assert.True(scheduler.ScheduledCount > 400, $"{scheduler.ScheduledCount} jobs");
        return values;
    }

    /// <summary>1 000 walkers with a camera in a corner, so that each level of detail is in use; shoves, arms handed back and looks at a point among them.</summary>
    [Fact]
    public void ACrowdAtEveryLevelOfDetailAllocatesNothing()
    {
        using var harness = new PhysicsHarness3D();
        var crowd = Crowd(harness, 1000, i => new Vector3((i % 32 * 4f) - 62f, 0f, (i / 32 * 4f) - 62f), new WalkerSettings());
        MeasureCrowd(harness, crowd, new Vector3(-70f, 1.7f, -70f), out var levels, frame =>
        {
            var world = harness.Tree.World;
            if (frame % 150 == 70)
            {
                for (var i = 0; i < 100; i += 3)
                    world.Walkers.ApplyImpulse(crowd[i], new Vector3(100f, 0f, 0f), At(world, crowd[i]) + new Vector3(-0.2f, 1.35f, 0f));
            }

            if (frame % 150 != 30)
                return;
            var gives = frame / 150 % 2 == 0;
            for (var i = 1; i < 100; i += 3)
            {
                ref var walker = ref world.Get<Walker>(crowd[i]);
                walker.Parts = gives ? LocomotionParts.All & ~LocomotionParts.Arms : LocomotionParts.All;
                (walker.LooksAt, walker.LookWeight) = (At(world, crowd[i]) + new Vector3(2f, 1.6f, 1f), gives ? 1f : 0f);
            }
        });
        Assert.Equal(4, levels);
    }

    [Theory]
    [InlineData(false, false, 1f)]
    [InlineData(true, false, 1f)]
    [InlineData(true, true, 1f)]
    [InlineData(true, true, 3f)]
    public void AMatchedCrowdAllocatesNothing(bool matchLegs, bool uneven, float strength)
    {
        using var harness = new PhysicsHarness3D();
        var settings = new WalkerSettings
        {
            Database = uneven ? MatchedLocomotionTests.UnevenDatabase : MatchedLocomotionTests.WalkerDatabase,
            MatchLegs = matchLegs,
            MatchLegsStrength = strength,
        };
        var crowd = Crowd(harness, 200, i => new Vector3((i % 16 * 8f) - 30f, 0f, (i / 16 * 12f) - 30f), settings, robots: false);
        var matched = 0;
        MeasureCrowd(harness, crowd, new Vector3(-30f, 1.7f, -30f), out var levels, _ => matched += harness.Tree.World.Walkers.MatchedFrameOf(crowd[0]) >= 0 ? 1 : 0);
        Assert.True(levels >= 3, $"{levels} levels of detail");
        Assert.True(matched > 100, $"the first one matched {matched} frames");
    }

    private static void MeasureCrowd(PhysicsHarness3D harness, Entity[] crowd, Vector3 eye, out int levels, Action<int> each)
    {
        using var scheduler = new JobScheduler(3, "Test job worker"); // its own, so that its workers' bytes are this test's
        var world = harness.Tree.World;
        world.Walkers.Scheduler = scheduler;
        world.Spawn(new LocalTransform(eye, Quaternion.CreateFromAxisAngle(Vector3.UnitY, -0.75f * MathF.PI), Vector3.One), default(GlobalTransform), new CameraView()); // along the crowd's diagonal
        var start = crowd.Select(entity => At(world, entity)).ToArray();
        var frame = 0;
        void Window()
        {
            for (var f = 0; f < 600; f++, frame++)
            {
                Steer(world, crowd, frame);
                each(frame);
                harness.Run(1);
            }
        }

        Window(); // every path taken once
        levels = crowd.Select(entity => world.Read<Walker>(entity).Detail).Distinct().Count();
        var allocated = AllocationGate.SmallestWindow(Window, elsewhere: () => scheduler.WorkerAllocatedBytes);
        Assert.True(allocated == 0, $"{allocated} B over 600 frames of {crowd.Length} walkers");
        for (var i = 0; i < crowd.Length; i += 37)
            Assert.True(Vector3.Distance(At(world, crowd[i]), start[i]) > 2f, $"walker {i} did not walk");
    }

    [Fact]
    public void AShovedWalkerIsFullDetailUntilThePushIsSpent()
    {
        using var scene = new GaitScene();
        var camera = Camera(scene);
        scene.Legs.SetDirection(Vector3.UnitX);
        scene.Run(1f);
        scene.World.Get<LocalTransform>(camera).Translation = scene.Position + new Vector3(0f, 1.6f, 200f);
        scene.Run(2f / 60f);
        Assert.Equal(LocomotionDetail.Off, scene.Legs.Detail);

        scene.ResetMeasures();
        scene.Legs.ApplyImpulse(new Vector3(0f, 0f, -100f), scene.Position + new Vector3(0f, 1.35f, 0.2f));
        scene.Run(2f / 60f);
        Assert.Equal(LocomotionDetail.Full, scene.Legs.Detail);
        scene.Run(4f);
        Assert.True(scene.Plants.Count > 0, "it caught the push without a step");
        Assert.False(scene.Legs.IsStaggering);
        Assert.Equal(LocomotionDetail.Off, scene.Legs.Detail);
    }

    [Fact]
    public void LevelOfDetailFollowsDistance()
    {
        using var scene = new GaitScene();
        var camera = Camera(scene);
        scene.Legs.SetDirection(Vector3.UnitX);
        scene.Run(1f);

        // The camera this far behind the walker along +Z (its default view looks down −Z, at the walker), or turned away.
        LocomotionDetail At(float distance, bool away = false)
        {
            var turned = Quaternion.CreateFromAxisAngle(Vector3.UnitY, away ? MathF.PI : 0f);
            scene.World.Set(camera, new LocalTransform(scene.Position + new Vector3(0f, 1.6f, distance), turned, Vector3.One));
            scene.Run(2f / 60f);
            return scene.Legs.Detail;
        }

        Assert.Equal(LocomotionDetail.Full, At(10f));
        Assert.Equal(LocomotionDetail.Full, At(24.5f));
        Assert.Equal(LocomotionDetail.Reduced, At(25.5f));
        Assert.Equal(LocomotionDetail.Reduced, At(59.5f));
        Assert.Equal(LocomotionDetail.Far, At(60.5f));
        Assert.Equal(LocomotionDetail.Far, At(149.5f));
        Assert.Equal(LocomotionDetail.Off, At(150.5f));
        Assert.Equal(LocomotionDetail.Off, At(30f, away: true));
        Assert.Equal(LocomotionDetail.Full, At(10f, away: true));

        // Far: the pose changes on every second frame only.
        At(100f);
        var skeleton = scene.Rig.Pose;
        var knee = scene.Rig.GetRigBone(HumanoidBone.LeftLowerLeg);
        var previous = skeleton.GetRotation(knee);
        var changed = 0;
        scene.Run(20f / 60f, () =>
        {
            var now = skeleton.GetRotation(knee);
            if (now != previous)
                changed++;
            previous = now;
        });
        Assert.InRange(changed, 9, 10);

        // Off: the clock goes on and nothing is written; back near, the walk resumes through the inertializer.
        At(10f);
        var recorder = new LocomotionRecorder(scene.Rig, "Skeleton");
        scene.Run(0.5f, () => recorder.Capture(scene.Time));
        At(200f);
        var phase = scene.Legs.Phase;
        var frozen = skeleton.GetRotation(knee);
        scene.Run(0.4f, () => recorder.Capture(scene.Time));
        Assert.NotEqual(phase, scene.Legs.Phase);
        Assert.Equal(frozen, skeleton.GetRotation(knee));
        At(10f);
        scene.Run(1f, () => recorder.Capture(scene.Time));
        Assert.Equal(LocomotionDetail.Full, scene.Legs.Detail);

        var clip = recorder.ToAnimation("resume");
        scene.Legs.Enabled = false;
        var report = AnimationChecks.Run(clip, scene.Rig, "Skeleton", new AnimationCheckOptions { Root = PoseRootMode.Motion });
        var spikes = report.Findings.Where(f => f.Check == "spike").ToList();
        Assert.True(spikes.Count == 0, string.Join("\n", spikes.Select(f =>
            string.Create(CultureInfo.InvariantCulture, $"{f.Subject} {f.From:0.00}-{f.To:0.00}: {f.Message}"))));
    }
}

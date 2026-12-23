using System.Globalization;
using System.Numerics;
using MainframeEngine.Tests.Physics;

namespace MainframeEngine.Tests.Animation.Procedural;

/// <summary>G1g.2d: crowds. The job path writes the poses the main thread writes, and the level of detail follows the camera.</summary>
public sealed class ProceduralCrowdTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the feet and their rays on the workers as well
    public void JobsAndTheMainThreadWriteIdenticalPoses(bool jolt)
    {
        var onTheMainThread = Record(jobs: false, jolt);
        var onJobs = Record(jobs: true, jolt);

        Assert.Equal(onTheMainThread.Count, onJobs.Count);
        for (var i = 0; i < onJobs.Count; i++)
            Assert.True(onTheMainThread[i].Equals(onJobs[i]), $"value {i} of {onJobs.Count}: {onTheMainThread[i]} on the main thread, {onJobs[i]} on jobs");
    }

    // Twelve walkers (thirteen nodes: one skeleton has two), two chunks of the job (skeletons and robots of nodes) walking, turning, running, stopping, shoved, handing their arms over
    // and looking at a point, over a kerb; every written joint's rotation and the hips' position, every frame.
    private static List<Vector4> Record(bool jobs, bool jolt)
    {
        using var scheduler = new JobScheduler(3, "Test job worker");
        using var harness = new PhysicsHarness3D(jolt: jolt);
        harness.AddFloor(size: 200f);
        harness.AddStaticBox(new Vector3(0f, 0.1f, 8f), new Vector3(40f, 0.2f, 2f), name: "Kerb");
        if (jobs)
            LocomotionCrowd.Of(harness.Tree).Scheduler = scheduler;
        var walkers = new ProceduralLocomotion3D[12];
        for (var i = 0; i < walkers.Length; i++)
        {
            var (body, legs) = GaitScene.Character($"Walker{i}", robot: i % 2 == 1);
            body.Position = new Vector3(i * 3f - 16f, 0f, 0f);
            legs.UseJobs = jobs;
            if (i == 6)
            {
                // A second walker for the arms of the same skeleton: only one of them may be written on a worker.
                legs.WriteMask = LocomotionParts.All & ~LocomotionParts.Arms;
                body.AddChild(new ProceduralLocomotion3D { Name = "Arms", Skeleton = "../Skeleton", DriveBody = false, WriteMask = LocomotionParts.Arms, UseJobs = jobs });
            }

            harness.Add(body);
            walkers[i] = legs;
        }

        var values = new List<Vector4>();
        for (var frame = 0; frame < 420; frame++)
        {
            if (frame == 30)
                foreach (var walker in walkers)
                    walker.SetDirection(Vector3.UnitZ);
            if (frame == 150)
                for (var i = 0; i < walkers.Length; i++)
                {
                    walkers[i].SetSpeed(i % 3 == 0 ? 3.5f : 1.3f);
                    walkers[i].SetDirection(new Vector3(i % 2 == 0 ? 1f : -1f, 0f, 1f));
                }

            if (frame == 200)
            {
                walkers[2].ApplyImpulse(new Vector3(100f, 0f, 0f), walkers[2].ParentNode3D!.GlobalPosition + new Vector3(-0.2f, 1.35f, 0f));
                walkers[3].WriteMask = LocomotionParts.All & ~LocomotionParts.Arms;
                walkers[4].LookAt(walkers[4].ParentNode3D!.GlobalPosition + new Vector3(2f, 1.6f, 1f));
            }

            if (frame == 300)
            {
                foreach (var walker in walkers)
                    walker.Stop();
                walkers[3].WriteMask = LocomotionParts.All;
                walkers[4].LookAt(null);
            }

            harness.Run(1);
            foreach (var walker in walkers)
            {
                var rig = walker.Rig!;
                for (var b = 0; b < HumanoidBones.Count; b++)
                    if (rig.GetRigBone((HumanoidBone)b) is var joint and >= 0 && !rig.IsVirtual((HumanoidBone)b))
                    {
                        var rotation = rig.PoseRotation(joint);
                        values.Add(new Vector4(rotation.X, rotation.Y, rotation.Z, rotation.W));
                    }

                values.Add(new Vector4(rig.PosePosition(rig.GetRigBone(HumanoidBone.Hips)), 0f));
                if (rig.JointsRoot is null) // the matrices the job solved
                    values.Add(new Vector4(rig.Skeleton.GetBoneGlobalPose(rig.GetRigBone(HumanoidBone.LeftHand)).Origin, rig.Skeleton.GetBoneGlobalPose(rig.GetRigBone(HumanoidBone.LeftFoot)).Origin.Y));
            }
        }

        foreach (var walker in walkers)
            Assert.True(walker.ParentNode3D!.GlobalPosition.Z > 3f, $"{walker.ParentNode3D.Name} did not walk");
        // One pose job a frame on the job path (the first frames initialise), and one of the feet on Jolt; none on the main thread.
        var each = !jobs ? 0 : harness.Server.Settings.UsesJolt ? 2 : 1;
        Assert.InRange(scheduler.ScheduledCount, 400 * each, 420 * each);
        return values;
    }

    [Fact]
    public void AFootPlantedHandlerRunsOnTheMainThreadAndMayFreeAWalker()
    {
        using var scheduler = new JobScheduler(3, "Test job worker");
        using var harness = new PhysicsHarness3D(jolt: true);
        harness.AddFloor(size: 200f);
        LocomotionCrowd.Of(harness.Tree).Scheduler = scheduler;
        var bodies = new Node3D[20];
        var thread = Environment.CurrentManagedThreadId;
        var planted = 0;
        for (var i = 0; i < bodies.Length; i++)
        {
            var (body, legs) = GaitScene.Character($"Walker{i}", robot: false);
            body.Position = new Vector3(i * 3f - 30f, 0f, 0f);
            var next = i + 1;
            legs.FootPlanted += (_, position, normal) =>
            {
                Assert.Equal(thread, Environment.CurrentManagedThreadId);
                Assert.InRange(position.Y, -0.01f, 0.01f);
                Assert.Equal(1f, normal.Y, 3);
                planted++;
                if (next % 4 == 1 && bodies[next].Tree is not null)
                    bodies[next].Free(); // it stepped in the same job
            };
            harness.Add(body);
            bodies[i] = body;
        }

        harness.Run(30);
        foreach (var body in bodies)
            body.GetNode<ProceduralLocomotion3D>("Locomotion").SetDirection(Vector3.UnitZ);
        harness.RunSeconds(2f);

        Assert.True(planted > 40, $"{planted} steps");
        for (var i = 0; i < bodies.Length; i++)
        {
            if (i % 4 == 1)
                Assert.Null(bodies[i].Tree);
            else
                Assert.True(bodies[i].GlobalPosition.Z > 1f, $"{bodies[i].Name} did not walk");
        }
    }

    [Fact]
    public void AShovedWalkerIsFullDetailUntilThePushIsSpent()
    {
        using var scene = new GaitScene();
        var camera = scene.Harness.Add(new Camera3D { Name = "Camera", Current = true });
        scene.Legs.SetDirection(Vector3.UnitX);
        scene.Run(1f);
        camera.GlobalPosition = scene.Body.GlobalPosition + new Vector3(0f, 1.6f, 200f);
        scene.Run(2f / 60f);
        Assert.Equal(LocomotionDetail.Off, scene.Legs.Detail);
        Assert.True(scene.Legs.InCrowd);

        var planted = 0;
        scene.Legs.FootPlanted += (_, _, _) => planted++;
        scene.Legs.ApplyImpulse(new Vector3(0f, 0f, -100f), scene.Body.GlobalPosition + new Vector3(0f, 1.35f, 0.2f));
        scene.Run(2f / 60f);
        Assert.Equal(LocomotionDetail.Full, scene.Legs.Detail);
        scene.Run(4f);
        Assert.True(planted > 0, "it caught the push without a step");
        Assert.False(scene.Legs.IsStaggering);
        Assert.Equal(LocomotionDetail.Off, scene.Legs.Detail);
    }

    [Fact]
    public void LevelOfDetailFollowsDistance()
    {
        using var scene = new GaitScene();
        var camera = scene.Harness.Add(new Camera3D { Name = "Camera", Current = true });
        scene.Legs.SetDirection(Vector3.UnitX);
        scene.Run(1f);

        // The camera this far behind the walker along +Z (its default view looks down −Z, at the walker), or turned away.
        LocomotionDetail At(float distance, bool away = false)
        {
            var body = scene.Body.GlobalPosition;
            camera.GlobalPosition = body + new Vector3(0f, 1.6f, distance);
            camera.RotationDegrees = new Vector3(0f, away ? 180f : 0f, 0f);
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
        var skeleton = scene.Rig.Skeleton;
        var knee = scene.Rig.GetRigBone(HumanoidBone.LeftLowerLeg);
        var previous = skeleton.GetBonePoseRotation(knee);
        var changed = 0;
        scene.Run(20f / 60f, () =>
        {
            var now = skeleton.GetBonePoseRotation(knee);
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
        var frozen = skeleton.GetBonePoseRotation(knee);
        scene.Run(0.4f, () => recorder.Capture(scene.Time));
        Assert.NotEqual(phase, scene.Legs.Phase);
        Assert.Equal(frozen, skeleton.GetBonePoseRotation(knee));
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

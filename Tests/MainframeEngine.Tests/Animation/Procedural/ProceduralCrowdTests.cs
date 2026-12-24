using System.Numerics;
using MainframeEngine.Tests.Physics;

namespace MainframeEngine.Tests.Animation.Procedural;

/// <summary>G1g.2d: crowds. The job path writes the poses the main thread writes (nodes; entities: <see cref="WalkerCrowdTests"/>).</summary>
public sealed class ProceduralCrowdTests
{
    [Fact]
    public void JobsAndTheMainThreadWriteIdenticalPoses()
    {
        var onTheMainThread = Record(jobs: false);
        var onJobs = Record(jobs: true);

        Assert.Equal(onTheMainThread.Count, onJobs.Count);
        for (var i = 0; i < onJobs.Count; i++)
            Assert.True(onTheMainThread[i].Equals(onJobs[i]), $"value {i} of {onJobs.Count}: {onTheMainThread[i]} on the main thread, {onJobs[i]} on jobs");
    }

    // Twelve walkers (thirteen nodes: one skeleton has two), two chunks of the job (skeletons and robots of nodes) walking, turning, running, stopping, shoved, handing their arms over
    // and looking at a point, over a kerb; every written joint's rotation and the hips' position, every frame.
    private static List<Vector4> Record(bool jobs)
    {
        using var scheduler = new JobScheduler(3, "Test job worker");
        using var harness = new PhysicsHarness3D();
        harness.AddFloor(size: 200f);
        harness.AddStaticBox(new Vector3(0f, 0.1f, 8f), new Vector3(40f, 0.2f, 2f), name: "Kerb");
        if (jobs)
            LocomotionCrowd.Of(harness.Tree).Scheduler = scheduler;
        var walkers = new ProceduralLocomotion3D[12];
        for (var i = 0; i < walkers.Length; i++)
        {
            var (body, legs) = NodeWalkers.Character($"Walker{i}", robot: i % 2 == 1);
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
        // One job of the feet and one of the poses a frame on the job path (the first frames initialise); none on the main thread.
        var each = jobs ? 2 : 0;
        Assert.InRange(scheduler.ScheduledCount, 400 * each, 420 * each);
        return values;
    }

    [Fact]
    public void AFootPlantedHandlerRunsOnTheMainThreadAndMayFreeAWalker()
    {
        using var scheduler = new JobScheduler(3, "Test job worker");
        using var harness = new PhysicsHarness3D();
        harness.AddFloor(size: 200f);
        LocomotionCrowd.Of(harness.Tree).Scheduler = scheduler;
        var bodies = new Node3D[20];
        var thread = Environment.CurrentManagedThreadId;
        var planted = 0;
        for (var i = 0; i < bodies.Length; i++)
        {
            var (body, legs) = NodeWalkers.Character($"Walker{i}", robot: false);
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
}

using System.Numerics;
using MainframeEngine.Tests.Physics;

namespace MainframeEngine.Tests.Animation.Procedural;

/// <summary>G1g.1d: a crowd of procedural walkers allocates nothing per frame once warm, shoves (G1g.3), hand-offs and look-at (G1g.2c) included.</summary>
public sealed class ProceduralLocomotionAllocationTests
{
    [Fact]
    public void ProceduralLocomotionAllocatesNothing()
    {
        using var harness = new PhysicsHarness3D();
        harness.AddFloor(size: 400f);
        var walkers = new ProceduralLocomotion3D[100];
        for (var i = 0; i < walkers.Length; i++)
        {
            // Half skeletons, half robots of nodes, on a 10 × 10 grid 4 m apart.
            var (body, legs) = GaitScene.Character($"Walker{i}", robot: i % 2 == 1);
            body.Position = new Vector3(i % 10 * 4f - 18f, 0f, i / 10 * 4f - 18f);
            harness.Add(body);
            walkers[i] = legs;
        }

        // A window of 600 frames: walk, turn, speed up into a run (the style switches), slow, stop, start again; shoves.
        var frame = 0;
        void Window()
        {
            for (var f = 0; f < 600; f++, frame++)
            {
                if (frame % 150 == 0)
                {
                    var leg = frame / 150 % 4;
                    for (var i = 0; i < walkers.Length; i++)
                    {
                        var walker = walkers[i];
                        if (leg == 3)
                        {
                            walker.Stop();
                            continue;
                        }

                        var angle = (leg + i % 4) * MathF.PI / 2f;
                        walker.SetDirection(new Vector3(MathF.Sin(angle), 0f, MathF.Cos(angle)));
                        walker.SetSpeed(leg == 1 ? 3.5f : 1.3f);
                    }
                }

                if (frame % 150 == 70)
                    for (var i = 0; i < walkers.Length; i += 3)
                    {
                        var at = walkers[i].ParentNode3D!.GlobalPosition;
                        walkers[i].ApplyImpulse(new Vector3(100f, 0f, 0f), at + new Vector3(-0.2f, 1.35f, 0f));
                    }

                // Layers (G1g.2c): the arms handed back and taken again, the head looking at a point and away.
                if (frame % 150 == 30)
                    for (var i = 1; i < walkers.Length; i += 3)
                    {
                        walkers[i].WriteMask = frame / 150 % 2 == 0 ? LocomotionParts.All & ~LocomotionParts.Arms : LocomotionParts.All;
                        walkers[i].LookAt(frame / 150 % 2 == 0 ? walkers[i].ParentNode3D!.GlobalPosition + new Vector3(2f, 1.6f, 1f) : null);
                    }

                harness.Run(1);
            }
        }

        var start = walkers.Select(w => w.ParentNode3D!.GlobalPosition).ToArray();
        Window(); // warm-up: every path taken once
        var allocated = AllocationGate.SmallestWindow(Window);
        Assert.True(allocated == 0, $"{allocated} B over 600 frames of 100 walkers");
        for (var i = 0; i < walkers.Length; i++)
        {
            Assert.Null(walkers[i].ConfigurationWarning);
            Assert.True(Vector3.Distance(walkers[i].ParentNode3D!.GlobalPosition, start[i]) > 2f, $"walker {i} did not walk");
        }
    }

    /// <summary>
    /// G1g.2d: 1 000 walkers on the job path (a scheduler of its own, so its workers' bytes are this test's), a camera in
    /// a corner of the crowd so every level of detail is in use, 600 frames: 0 B on the main thread and on the workers.
    /// </summary>
    [Fact]
    public void ProceduralCrowdAllocatesNothing()
    {
        using var scheduler = new JobScheduler(3, "Test job worker");
        using var harness = new PhysicsHarness3D();
        harness.AddFloor(size: 400f);
        LocomotionCrowd.Of(harness.Tree).Scheduler = scheduler;
        // Looking along the crowd's diagonal from a corner: walkers from 2 m to beyond 150 m away, and some behind it.
        harness.Add(new Camera3D { Name = "Camera", Current = true, Position = new Vector3(-70f, 1.7f, -70f), RotationDegrees = new Vector3(0f, -135f, 0f) });
        var walkers = new ProceduralLocomotion3D[1000];
        for (var i = 0; i < walkers.Length; i++)
        {
            var (body, legs) = GaitScene.Character($"Walker{i}", robot: i % 2 == 1);
            body.Position = new Vector3(i % 32 * 4f - 62f, 0f, i / 32 * 4f - 62f);
            harness.Add(body);
            walkers[i] = legs;
        }

        var frame = 0;
        void Window()
        {
            for (var f = 0; f < 600; f++, frame++)
            {
                if (frame % 150 == 0)
                {
                    var leg = frame / 150 % 4;
                    for (var i = 0; i < walkers.Length; i++)
                    {
                        if (leg == 3)
                        {
                            walkers[i].Stop();
                            continue;
                        }

                        var angle = (leg + i % 4) * MathF.PI / 2f;
                        walkers[i].SetDirection(new Vector3(MathF.Sin(angle), 0f, MathF.Cos(angle)));
                        walkers[i].SetSpeed(leg == 1 ? 3.5f : 1.3f);
                    }
                }

                harness.Run(1);
            }
        }

        var start = walkers.Select(w => w.ParentNode3D!.GlobalPosition).ToArray();
        Window(); // warm-up: every path and level taken once
        var levels = walkers.Select(w => w.Detail).Distinct().Count();
        var allocated = long.MaxValue;
        for (var attempt = 0; attempt < AllocationGate.MaxWindows && allocated != 0; attempt++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread() + scheduler.WorkerAllocatedBytes;
            Window();
            allocated = Math.Min(allocated, GC.GetAllocatedBytesForCurrentThread() + scheduler.WorkerAllocatedBytes - before);
        }

        Assert.True(allocated == 0, $"{allocated} B over 600 frames of 1 000 walkers");
        Assert.Equal(4, levels);
        for (var i = 0; i < walkers.Length; i += 37)
            Assert.True(Vector3.Distance(walkers[i].ParentNode3D!.GlobalPosition, start[i]) > 2f, $"walker {i} did not walk");
    }
}

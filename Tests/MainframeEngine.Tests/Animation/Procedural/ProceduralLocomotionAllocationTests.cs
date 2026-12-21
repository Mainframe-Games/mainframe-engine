using System.Numerics;
using MainframeEngine.Tests.Physics;

namespace MainframeEngine.Tests.Animation.Procedural;

/// <summary>G1g.1d: a crowd of procedural walkers allocates nothing per frame once warm, shoves (G1g.3) included.</summary>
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
}

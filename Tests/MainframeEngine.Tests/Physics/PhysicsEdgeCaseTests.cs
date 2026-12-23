using System.Numerics;

namespace MainframeEngine.Tests.Physics;

/// <summary>Degenerate data, signal pairing and space lifecycle edge cases (code-review regressions).</summary>
[Collection(nameof(SerialBox2D))]
public class PhysicsEdgeCaseTests
{
    private readonly bool _jolt;

    public PhysicsEdgeCaseTests()
        : this(jolt: false)
    {
    }

    protected PhysicsEdgeCaseTests(bool jolt) => _jolt = jolt;

    [Fact]
    public void DegenerateShapesAreSkippedWithoutBreakingTheStep()
    {
        using var h = new PhysicsHarness3D(jolt: _jolt);
        var flat = new StaticBody3D { Name = "Flat" };
        flat.AddChild(new CollisionShape3D { Shape = new ConvexPolygonShape3D { Points = [Vector3.Zero, Vector3.UnitX, Vector3.UnitZ, Vector3.One with { Y = 0 }] } });
        flat.AddChild(new CollisionShape3D { Shape = new BoxShape3D(), Position = new Vector3(5, 0, 0) });
        h.Add(flat);
        var squashed = h.AddBox(new Vector3(0, 5, 0), name: "Squashed");
        ((CollisionShape3D)squashed.GetChild(0)).Scale = new Vector3(1, 0, 1);
        h.Run(5); // logs, does not throw

        Assert.True(h.Query.RayCast(new Vector3(5, 5, 0), new Vector3(5, -5, 0), out var hit)); // the valid sibling shape works
        Assert.Same(flat, hit.Collider);
    }

    [Fact]
    public void TinyTwoDimensionalShapesDoNotCrash()
    {
        using var h = new PhysicsHarness2D();
        var area = new Area2D { Name = "Area" };
        area.AddChild(new CollisionShape2D { Shape = new SegmentShape2D { A = Vector2.Zero, B = new Vector2(0.1f, 0) } });
        area.AddChild(new CollisionShape2D { Shape = new CapsuleShape2D { Radius = 10, Height = 20 } }); // a circle
        h.Add(area);
        var wall = new StaticBody2D { Name = "Wall" };
        wall.AddChild(new CollisionShape2D { Shape = new ConcavePolygonShape2D { Segments = [Vector2.Zero, new Vector2(0.2f, 0), new(0, 0), new(100, 0)] } });
        h.Add(wall);
        h.Run(3);

        area.CollisionMask = 3;
        wall.CollisionLayer = 2;
        wall.PhysicsMaterial = new PhysicsMaterial { Friction = 1 };
        ((CollisionShape2D)wall.GetChild(0)).Position = new Vector2(0, 5); // rebuild
        h.Run(3);
        Assert.True(area.OverlapsBody(wall));
    }

    [Fact]
    public void MovingAStaticPlatformWakesBodiesResting2D()
    {
        using var h = new PhysicsHarness2D();
        var platform = h.AddStaticBox(new Vector2(0, 50), new Vector2(400, 100), name: "Platform");
        var box = h.AddBox(new Vector2(0, -25));
        h.RunSeconds(3f);
        Assert.True(box.Sleeping);

        platform.Position = new Vector2(0, 250);
        h.RunSeconds(1f);
        Assert.True(box.Position.Y > 100, $"box at {box.Position}");
    }

    [Fact]
    public void ExitIsDeliveredWhenTheOtherBodyIsFreedEarlierInTheSameDispatch()
    {
        using var h = new PhysicsHarness3D(jolt: _jolt);
        var a = h.AddArea(new Vector3(0, 0, 0), new Vector3(2, 2, 2), "A");
        var b = h.AddArea(new Vector3(0.5f, 0, 0), new Vector3(2, 2, 2), "B");
        var x = h.AddBox(Vector3.Zero, 0.2f, "X");
        x.GravityScale = 0;
        var log = new List<string>();
        a.BodyExited += n =>
        {
            log.Add("A-" + n.Name);
            n.Free(); // frees X while B's exit for it is still queued
        };
        b.BodyExited += n => log.Add($"B-{n.Name}{(Node.IsInstanceValid(n) ? "" : " (freed)")}");
        h.Run(1);

        x.Teleport(Transform3D.FromTrs(new Vector3(50, 0, 0), Quaternion.Identity, Vector3.One));
        h.Run(1);
        Assert.Equal(["A-X", "B-X (freed)"], log);
    }

    [Fact]
    public void TurningContactMonitorOffReportsTheExits()
    {
        using var h = new PhysicsHarness3D(jolt: _jolt);
        h.AddFloor();
        var box = h.AddBox(new Vector3(0, 0.5f, 0));
        box.ContactMonitor = true;
        var log = new List<string>();
        box.BodyEntered += n => log.Add("enter " + n.Name);
        box.BodyExited += n => log.Add("exit " + n.Name);
        h.Run(10);
        box.ContactMonitor = false;
        h.Run(2);
        Assert.Equal(["enter Floor", "exit Floor"], log);
    }

    [Fact]
    public void KinematicBodiesIgnoreAxisLocks()
    {
        using var h = new PhysicsHarness3D(jolt: _jolt);
        var body = h.AddBox(Vector3.Zero);
        body.AxisLocks = AxisLock.LinearX;
        body.Mode = RigidBodyMode.Kinematic;
        body.PhysicsInterpolation = false;
        h.Run(1);
        body.Position = new Vector3(3, 0, 0);
        h.Run(2);
        Assert.Equal(3, body.Position.X, 3);
    }

    [Fact]
    public void SpacesAreCreatedMidStepAndReleasedWithTheirViewport()
    {
        using var h = new PhysicsHarness3D(jolt: _jolt);
        var area = h.AddArea(Vector3.Zero, new Vector3(4, 4, 4));
        var box = h.AddBox(Vector3.Zero);
        box.GravityScale = 0;
        var viewport = new SceneViewport { Name = "Sub" };
        h.Add(viewport);
        area.BodyEntered += _ => viewport.AddChild(new StaticBody3D { Name = "Late" }); // first body of a new world, mid-step
        h.Run(2);
        Assert.Equal(2, h.Server.Spaces.Count);
        Assert.NotNull(viewport.World3D.PhysicsSpace);

        viewport.Free();
        h.Run(1);
        Assert.Single(h.Server.Spaces);
        Assert.Null(viewport.World3D.PhysicsSpace);
    }

    [Fact]
    public void PhysicsInterpolationCanBeToggledWithoutARebuild()
    {
        using var h = new PhysicsHarness3D(jolt: _jolt);
        var box = h.AddBox(new Vector3(0, 100, 0));
        h.Run(5);
        h.Run(1, PhysicsHarness3D.Step * 1.5f); // render pose is between steps now
        box.PhysicsInterpolation = false;          // snaps to the physics pose
        var physics = box.Position;
        h.Run(1, PhysicsHarness3D.Step * 0.25f);   // no step: stays at the physics pose
        Assert.Equal(physics, box.Position);
    }

    // Issue #487: outside the steps a body's node shows the interpolated pose, a part of a step behind the body. A parent
    // written every frame must not put the body back there.
    [Theory]
    [InlineData(1f)] // whole-step frames: the pose shown is the previous step's
    [InlineData(0.7f)]
    [InlineData(1.6f)]
    public void ABodyUnderAParentWrittenEveryFrameFallsLikeAFreeOne(float stepsPerFrame)
    {
        using var h = new PhysicsHarness3D(jolt: _jolt);
        var parent = h.Add(new Node3D { Name = "Parent", Position = new Vector3(20, 0, 0) });
        var carried = new RigidBody3D { Name = "Carried", Position = new Vector3(0, 100, 0) };
        carried.AddChild(new CollisionShape3D { Shape = new BoxShape3D() });
        parent.AddChild(carried);
        var free = h.AddBox(new Vector3(0, 100, 0));

        for (var frame = 0; frame < 60; frame++)
        {
            h.Run(1, PhysicsHarness3D.Step * stepsPerFrame);
            parent.Rotation = Quaternion.Identity; // the same value: a write, not a move
        }

        Assert.True(free.GlobalPosition.Y < 98f, $"the free box fell to {free.GlobalPosition.Y}");
        Assert.Equal(free.GlobalPosition.Y, carried.GlobalPosition.Y, 3);
        Assert.Equal(free.LinearVelocity.Y, carried.LinearVelocity.Y, 3);
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(0.7f)]
    public void ABodyUnderAMovingParentIsCarriedAndKeepsItsOwnMotion(float stepsPerFrame)
    {
        using var h = new PhysicsHarness3D(jolt: _jolt);
        var parent = h.Add(new Node3D { Name = "Parent", Position = new Vector3(20, 0, 0) });
        var carried = new RigidBody3D { Name = "Carried", Position = new Vector3(0, 100, 0) };
        carried.AddChild(new CollisionShape3D { Shape = new BoxShape3D() });
        parent.AddChild(carried);
        var free = h.AddBox(new Vector3(0, 100, 0));

        for (var frame = 0; frame < 60; frame++)
        {
            h.Run(1, PhysicsHarness3D.Step * stepsPerFrame);
            parent.Position += new Vector3(0.05f, 0, 0);
        }

        h.Run(1, PhysicsHarness3D.Step * stepsPerFrame);
        Assert.True(free.GlobalPosition.Y < 98f, $"the free box fell to {free.GlobalPosition.Y}");
        Assert.Equal(free.GlobalPosition.Y, carried.GlobalPosition.Y, 2);
        Assert.Equal(20f + 60 * 0.05f, carried.GlobalPosition.X, 2); // carried by the parent's 3 m
        Assert.Equal(0f, carried.Position.X, 2);
    }

    [Fact]
    public void WritingAnInterpolatedBodyItselfStillTeleportsIt()
    {
        using var h = new PhysicsHarness3D(jolt: _jolt);
        var box = h.AddBox(new Vector3(0, 100, 0));
        h.Run(5);
        h.Run(1, PhysicsHarness3D.Step * 1.5f); // the node shows a pose between two steps
        box.Position = new Vector3(5, 50, 5);
        h.Space.FlushForQuery();
        h.Run(1, PhysicsHarness3D.Step * 0.25f); // no step
        Assert.Equal(new Vector3(5, 50, 5), box.Position);
    }
}

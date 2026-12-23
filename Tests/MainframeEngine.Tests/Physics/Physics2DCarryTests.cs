using System.Numerics;

namespace MainframeEngine.Tests.Physics;

/// <summary>
/// Issue #487 in 2D: outside the steps a body's node shows the interpolated pose, a part of a step behind the body. A
/// parent written every frame must not put the body back there; a write to the body itself still teleports it.
/// </summary>
[Collection(nameof(SerialBox2D))]
public sealed class Physics2DCarryTests
{
    private static RigidBody2D AddCarried(Node2D parent)
    {
        var carried = new RigidBody2D { Name = "Carried", Position = new Vector2(0, -10000) };
        carried.AddChild(new CollisionShape2D { Shape = new RectangleShape2D { Size = new Vector2(50) } });
        parent.AddChild(carried);
        return carried;
    }

    [Theory]
    [InlineData(1f)] // whole-step frames: the pose shown is the previous step's
    [InlineData(0.7f)]
    [InlineData(1.6f)]
    public void ABodyUnderAParentWrittenEveryFrameFallsLikeAFreeOne(float stepsPerFrame)
    {
        using var h = new PhysicsHarness2D();
        var parent = h.Add(new Node2D { Name = "Parent", Position = new Vector2(2000, 0) });
        var carried = AddCarried(parent);
        var free = h.AddBox(new Vector2(0, -10000));

        for (var frame = 0; frame < 60; frame++)
        {
            h.Run(1, PhysicsHarness2D.Step * stepsPerFrame);
            parent.Rotation = 0f; // the same value: a write, not a move
        }

        Assert.True(free.GlobalPosition.Y > -9900f, $"the free box fell to {free.GlobalPosition.Y}");
        Assert.Equal(free.GlobalPosition.Y, carried.GlobalPosition.Y, 1);
        Assert.Equal(free.LinearVelocity.Y, carried.LinearVelocity.Y, 1);
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(0.7f)]
    public void ABodyUnderAMovingParentIsCarriedAndKeepsItsOwnMotion(float stepsPerFrame)
    {
        using var h = new PhysicsHarness2D();
        var parent = h.Add(new Node2D { Name = "Parent", Position = new Vector2(2000, 0) });
        var carried = AddCarried(parent);
        var free = h.AddBox(new Vector2(0, -10000));

        for (var frame = 0; frame < 60; frame++)
        {
            h.Run(1, PhysicsHarness2D.Step * stepsPerFrame);
            parent.Position += new Vector2(5, 0);
        }

        h.Run(1, PhysicsHarness2D.Step * stepsPerFrame);
        Assert.True(free.GlobalPosition.Y > -9900f, $"the free box fell to {free.GlobalPosition.Y}");
        Assert.Equal(free.GlobalPosition.Y, carried.GlobalPosition.Y, 0);
        Assert.Equal(2000f + 60 * 5f, carried.GlobalPosition.X, 0); // carried by the parent's 300 px
        Assert.Equal(0f, carried.Position.X, 0);
    }

    [Fact]
    public void WritingAnInterpolatedBodyItselfStillTeleportsIt()
    {
        using var h = new PhysicsHarness2D();
        var box = h.AddBox(new Vector2(0, -10000));
        h.Run(5);
        h.Run(1, PhysicsHarness2D.Step * 1.5f); // the node shows a pose between two steps
        box.Position = new Vector2(500, -5000);
        h.Space.FlushForQuery();
        h.Run(1, PhysicsHarness2D.Step * 0.25f); // no step
        Assert.Equal(new Vector2(500, -5000), box.Position);
    }
}

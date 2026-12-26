using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo.Tests;

/// <summary>The mannequins that stand in for people stand, walk and run as what they are attached to does, and face where it goes.</summary>
[Collection(nameof(SerialRmlUi))]
public sealed class FiguresTests() : SceneTest("paths_3d", static servers => servers.Register(new PhysicsServer3D(new PhysicsSettings3D())))
{
    [Fact]
    public void TheRiderStandsOnTheLiftAndRunsWhenItIsWalked()
    {
        Tick(60);
        Assert.Equal("idle", Read<Animator>("riderFigure").Clip.Value); // though the lift moves
        Tree.Input.ActionPress("move_right");
        Tick(20);
        Assert.Equal("run", Read<Animator>("riderFigure").Clip.Value);
        Assert.True(Facing("riderFigure").X > 0.9f, $"{Facing("riderFigure")}");
        Tree.Input.ActionRelease("move_right");
        Tick(5);
        Assert.Equal("idle", Read<Animator>("riderFigure").Clip.Value);
    }

    [Fact]
    public void TheGuardFacesWhereItGoes()
    {
        Tick(120);
        var way = Vector3.Normalize(Read<BodyVelocity3D>("guard").Linear with { Y = 0 });
        var facing = Vector3.Transform(Facing("guardFigure"), Read<LocalTransform>("guard").Rotation);
        Assert.True(Vector3.Dot(way, facing) > 0.9f, $"goes {way}, faces {facing}");
    }

    private Vector3 Facing(string figure) => Vector3.Transform(Vector3.UnitZ, Read<LocalTransform>(figure).Rotation);
}

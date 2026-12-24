using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo.Tests;

[Collection(nameof(SerialRmlUi))]
public sealed class Paths3DSceneTests() : SceneTest("paths_3d", static servers => servers.Register(new PhysicsServer3D(new PhysicsSettings3D())))
{
    private Vector3 PlaceOf(string id) => Read<LocalTransform>(id).Translation;

    [Fact]
    public void TheRiderRidesTheLiftUpAndDown()
    {
        Tick(30);
        var offset = PlaceOf("rider") - PlaceOf("lift");
        var highest = 0f;
        for (var i = 0; i < 360; i++) // 6 s: up to the landing (2.8 s) and back down
        {
            Tick();
            highest = MathF.Max(highest, PlaceOf("rider").Y);
            Assert.True(Vector3.Distance(PlaceOf("rider") - PlaceOf("lift"), offset) < 0.01f, $"frame {i}: {PlaceOf("rider") - PlaceOf("lift")}, not {offset}");
        }

        Assert.True(highest > Paths3DScene.LiftTop.Y, $"the rider only reached {highest}");
    }

    [Fact]
    public void TheGuardJoinsItsRouteAndCompletesALap()
    {
        var guard = Read<Guard3D>("guard");
        var length = guard.Route.Value!.GetBakedLength();
        Tick((int)((length + 6f) / guard.Speed * 60f * 1.3f));
        Assert.True(Read<Guard3D>("guard").Travelled >= length, $"walked {Read<Guard3D>("guard").Travelled} of {length}");
    }

    [Fact]
    public void TheControlsRideTheRailAndScaleThePlatforms()
    {
        Assert.False(Read<CameraView>("rail camera").Enabled);
        Panel.Set("rail", true);
        Panel.Set("speed", 2f);
        Tick();
        Assert.True(Read<CameraView>("rail camera").Enabled);
        Assert.Equal(PlaceOf("rail camera"), World.Resource<SceneView>().Position);
        Assert.Equal(Paths3DScene.LiftSpeed * 2f, Read<PathFollower3D>("lift").Speed);
        Panel.Set("paused", true);
        Tick(2);
        var turn = Read<LocalTransform>("turntable").Rotation;
        Tick(5);
        Assert.Equal(turn, Read<LocalTransform>("turntable").Rotation);
    }

    [Fact]
    public void TheJumpButtonHasTheRiderLeaveTheLift()
    {
        Tick(30);
        Press("jump");
        Tick(5);
        Assert.False(Read<Character3D>("rider").OnFloor);
        Tick(90);
        Assert.True(Read<Character3D>("rider").OnFloor);
    }

    [Fact]
    public void DotsShowTheCurves()
    {
        var dots = Read<MultiMeshInstance>("lift path").Instances.Value!;
        Assert.Equal(9, dots.InstanceCount); // 4.5 m, one every half metre
        Assert.Equal(Paths3DScene.LiftBottom, dots.GetInstanceTransform(0).Origin);
    }
}

using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo.Tests;

/// <summary>Physics 2D: the rain, the clicks, the joints and the controls.</summary>
[Collection(nameof(SerialRmlUi))]
public sealed class Physics2DSceneTests() : SceneTest("physics_2d", static servers => servers.Register(new PhysicsServer2D(new PhysicsSettings2D())))
{
    private PhysicsServer2D Physics => Servers.Get<PhysicsServer2D>()!;

    private int Bodies => World.Query<Dropped2D>().EntityCount;

    private Vector2 PlaceOf(string id) => Read<LocalTransform2D>(id).Translation;

    /// <summary>No bodies, which would land on the bridge and get under the car.</summary>
    private void StopTheRain()
    {
        World.Get<Rain2D>(this["rain"]).Bodies = 0;
        World.Despawn(World.Query<Dropped2D>());
    }

    [Fact]
    public void FortyBodiesRainOntoTheGroundAndResetHasThemRainAgain()
    {
        Tick(60);
        Assert.Equal((40, 40), (Bodies, Panel.Get<int>("count"))); // the rain stops
        Tick(540);
        foreach (var chunk in World.Query<Dropped2D, LocalTransform2D>())
        {
            foreach (ref readonly var place in chunk.ReadColumn<LocalTransform2D>())
                Assert.InRange(place.Translation.Y, -500f, 330f);
        }

        Press("reset");
        Assert.InRange(Bodies, 1, 3);
        Tick(60);
        Assert.Equal(40, Bodies);
    }

    [Fact]
    public void AClickDropsABodyThereAndItLeavesWithTheScene()
    {
        StopTheRain();
        Click(new Vector2(640, 360)); // the middle of the view: where the camera is
        Assert.Equal(1, Bodies);
        Vector2 Place()
        {
            foreach (var chunk in World.Query<Dropped2D, LocalTransform2D>())
                return chunk.ReadColumn<LocalTransform2D>()[0].Translation;
            return default;
        }

        Assert.InRange(Vector2.Distance(Place(), PlaceOf("camera")), 0f, 5f);
        Tick(20);
        Assert.True(Place().Y > 5f, $"it fell: {Place()}");
        Tree.Show(DemoScenes.ById("basic_2d")!);
        Assert.Equal(0, World.Query<Body2D>().EntityCount);
    }

    [Fact]
    public void TheChainHangsTheBridgeHoldsAndTheCarDrives()
    {
        StopTheRain();
        var start = PlaceOf("car").X;
        Tick(120);
        for (var i = 0; i < Physics2DScene.Links; i++)
            Assert.True(Read<JointState>($"chain pin{i}").Holds, $"chain pin{i}");
        var last = PlaceOf($"link{Physics2DScene.Links - 1}");
        Assert.True(last.Y > -330 + Physics2DScene.Links * 24 * 0.7f, $"the chain hangs: {last}");
        Assert.True(MathF.Abs(PlaceOf("car").X - start) > 50f, $"the car drove: {start} → {PlaceOf("car").X}");
        Assert.True(Read<JointState>("left wheel joint").Holds);
        for (var i = 0; i <= Physics2DScene.Planks; i++)
            Assert.True(Read<JointState>($"bridge pin{i}").Holds, $"bridge pin{i}");
    }

    [Fact]
    public void ABrokenBridgeIsMendedByReset()
    {
        StopTheRain();
        Tick(30);
        ref var pin = ref World.Get<BodyJoint2D>(this["bridge pin4"]);
        var force = pin.BreakForce;
        pin.BreakForce = 1f;
        Tick(60);
        Assert.True(Read<BodyJoint2D>("bridge pin4").Broken);
        Assert.False(Read<JointState>("bridge pin4").Holds);
        Assert.True(PlaceOf("plank4").Y > 270f, $"it hangs down: {PlaceOf("plank4")}");

        World.Get<BodyJoint2D>(this["bridge pin4"]).BreakForce = force;
        Press("reset");
        StopTheRain();
        Tick(120);
        Assert.True(Read<JointState>("bridge pin4").Holds);
        Assert.InRange(PlaceOf("plank4").Y, 230f, 260f);
    }

    [Fact]
    public void TheLiftFollowsItsTargetAndCarriesItsCrates()
    {
        StopTheRain();
        var (top, bottom) = (float.MaxValue, float.MinValue);
        for (var i = 0; i < 60 * 3; i++)
        {
            Tick();
            var platform = PlaceOf("platform");
            var target = PlaceOf("lift") + Read<JointPull2D>("lift").Offset;
            Assert.True(Vector2.Distance(platform, target) < 10f, $"frame {i}: the platform at {platform}, its target at {target}");
            (top, bottom) = (MathF.Min(top, platform.Y), MathF.Max(bottom, platform.Y));
        }

        Assert.True(bottom - top > 150f, $"it travelled: {top} to {bottom}");
        for (var i = 0; i < Physics2DScene.CratesAt.Length; i++)
        {
            var (crate, platform) = (PlaceOf($"crate{i}"), PlaceOf("platform"));
            Assert.True(crate.Y < platform.Y && MathF.Abs(crate.X - platform.X) < Physics2DScene.PlatformSize.X / 2, $"crate{i} rides the platform: {crate}, the platform at {platform}");
        }

        Press("reset");
        Assert.InRange(Vector2.Distance(PlaceOf("platform"), Physics2DScene.PlatformAt), 0f, 3f);
    }

    [Fact]
    public void TheCarTurnsBackAtTheEndsOfItsRange()
    {
        StopTheRain();
        var highest = float.MinValue;
        for (var i = 0; i < 60 * 12; i++)
        {
            Tick();
            highest = MathF.Max(highest, PlaceOf("car").X);
        }

        var car = Read<Car2D>("car");
        Assert.True(car.Turns >= 2, $"{car.Turns} turns");
        Assert.InRange(highest, car.Range.Y - 10, car.Range.Y + 150);
    }

    [Fact]
    public void ThePanelDrivesTheDebugDrawAndRestoresIt()
    {
        Assert.Equal((false, false), (Physics.DebugDrawEnabled, Physics.DebugDrawJoints));
        Panel.Set("shapes", true);
        Panel.Set("joints", true);
        Tick();
        Assert.Equal((true, true), (Physics.DebugDrawEnabled, Physics.DebugDrawJoints));
        Tree.Show(DemoScenes.ById("basic_2d")!);
        Tick(2);
        Assert.Equal((false, false), (Physics.DebugDrawEnabled, Physics.DebugDrawJoints));
    }
}

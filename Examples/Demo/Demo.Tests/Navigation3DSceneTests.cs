using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo.Tests;

/// <summary>Navigation 3D: the saved grid is what a bake of the walls gives, the capsules walk to the target and to the next one, and the controls.</summary>
[Collection(nameof(SerialRmlUi))]
public sealed class Navigation3DSceneTests() : CapsuleSceneTest("navigation_3d", Navigation3DScene.ChaserCount)
{
    [Fact]
    public void TheSavedGridIsWhatABakeOfTheWallsGives()
    {
        var cells = Read<WalkableGrid3D>("grid").Cells.Value!;
        var saved = cells.Solid;
        Assert.Equal(Navigation3DScene.BakedData().Solid, saved);
        Assert.True(GroundBaker.Bake(World, this["grid"], out var error), error);
        Assert.Equal(saved, cells.Solid);
        Assert.True(cells.SolidCount > 100);
    }

    [Fact]
    public void EveryCapsuleWalksToTheTargetAndStaysOnTheFloor()
    {
        AllArrive(0.6f, 0.8f);
        ClickOn(new Vector3(-9.5f, 0, -4.5f)); // behind the long wall, round its end
        AllArrive(0.6f, 0.8f);
    }

    [Fact]
    public void ThePanelDrivesTheDebugDrawAndRestoresIt()
    {
        Assert.True(Navigation.DebugDrawEnabled);
        Panel.Set("debug", false);
        Tick();
        Assert.False(Navigation.DebugDrawEnabled);
        Panel.Set("debug", true);
        Tick();
        Tree.Show(DemoScenes.ById("basic_3d")!);
        Tick(2);
        Assert.False(Navigation.DebugDrawEnabled);
    }
}

/// <summary>One of the two scenes with capsules that walk to a target in 3D.</summary>
public abstract class CapsuleSceneTest(string scene, int capsules) : SceneTest(scene, static servers =>
{
    servers.Register(new PhysicsServer3D(new PhysicsSettings3D()));
    servers.Register(new NavigationServer3D());
})
{
    protected NavigationServer3D Navigation => Servers.Get<NavigationServer3D>()!;

    /// <summary>Runs until all have arrived, with the middle of each between these heights.</summary>
    protected void AllArrive(float lowest, float highest)
    {
        Tick(3); // a new target is seen
        for (var tick = 0; tick < 60 * 40 && Panel.Get<int>("arrived") < capsules; tick++)
            Tick();
        Assert.Equal((capsules, capsules), (Panel.Get<int>("total"), Panel.Get<int>("arrived")));
        for (var i = 0; i < capsules; i++)
        {
            var place = Read<LocalTransform>($"chaser{i}").Translation;
            Assert.InRange(place.Y, lowest, highest);
            Assert.True(Vector3.Distance(place, Read<LocalTransform>("target").Translation) < 1.7f);
        }
    }

    /// <summary>Clicks where the camera sees a place.</summary>
    protected void ClickOn(Vector3 place)
    {
        var camera = Read<LocalTransform>("camera");
        var seen = Vector3.Transform(place - camera.Translation, Quaternion.Conjugate(camera.Rotation));
        var scale = 360f / (MathF.Tan(float.DegreesToRadians(Read<CameraView>("camera").Fov) / 2f) * -seen.Z); // the window is 720 high
        Click(new Vector2(640f + seen.X * scale, 360f - seen.Y * scale));
        Assert.True(Vector3.Distance(place, Read<LocalTransform>("target").Translation) < 0.1f, $"the target is at {Read<LocalTransform>("target").Translation}");
    }
}

using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo.Tests;

/// <summary>Navigation Mesh 2D: the saved ground is what a bake of the scene gives, the chasers cross a ferry and reach the far bank without wading, the pond is cut out or not, and the controls.</summary>
[Collection(nameof(SerialRmlUi))]
public sealed class NavigationMesh2DSceneTests() : SceneTest("navmesh_2d", static servers =>
{
    servers.Register(new PhysicsServer2D(new PhysicsSettings2D()));
    servers.Register(new NavigationServer2D());
})
{
    private NavigationServer2D Navigation => Servers.Get<NavigationServer2D>()!;

    private NavigationMap2D Map => Navigation.GetMap(Tree.Root.World2D);

    private NavigationPolygon Mesh(string id) => Read<WalkableArea2D>(id).Mesh.Value!;

    [Fact]
    public void TheSavedGroundIsWhatABakeOfTheSceneGives()
    {
        foreach (var id in new[] { "hall", "bank" })
        {
            var (vertices, count) = (Mesh(id).Vertices, Mesh(id).PolygonCount);
            Assert.True(count > 0);
            Assert.True(GroundBaker.Bake(World, this[id], out var error), error);
            Assert.Equal(vertices, Mesh(id).Vertices);
            Assert.Equal(count, Mesh(id).PolygonCount);
        }

        Assert.Equal(Mesh("hall").PolygonCount + Mesh("bank").PolygonCount, Panel.Get<int>("polygons"));
        Assert.True(Map.IsLinkConnected(this["ferry0"]) && Map.IsLinkConnected(this["ferry1"]));
    }

    [Fact]
    public void EveryChaserFerriesAcrossToTheTarget()
    {
        for (var tick = 0; tick < 60 * 40 && Panel.Get<int>("arrived") < NavigationMesh2DScene.ChaserCount; tick++)
        {
            Tick();
            for (var i = 0; i < NavigationMesh2DScene.ChaserCount; i++)
            {
                var x = Read<LocalTransform2D>($"chaser{i}").Translation.X;
                Assert.False(x > NavigationMesh2DScene.River.Position.X + 2f && x < NavigationMesh2DScene.River.End.X - 2f, $"chaser {i} in the river at tick {tick}"); // they hop it
            }
        }

        Assert.Equal((NavigationMesh2DScene.ChaserCount, NavigationMesh2DScene.ChaserCount), (Panel.Get<int>("total"), Panel.Get<int>("arrived")));
        Assert.True(Panel.Get<int>("crossings") >= NavigationMesh2DScene.ChaserCount, $"{Panel.Get<int>("crossings")} crossings");
        for (var i = 0; i < NavigationMesh2DScene.ChaserCount; i++)
            Assert.True(Read<LocalTransform2D>($"chaser{i}").Translation.X > NavigationMesh2DScene.River.End.X);
    }

    [Fact]
    public void ThePondIsCutOutOrNot()
    {
        var inPond = new Vector2(-330, 150);
        Assert.NotEqual(inPond, Map.GetClosestPoint(inPond));
        Panel.Set("pond", false);
        Tick(2);
        Assert.Equal(inPond, Map.GetClosestPoint(inPond));
        Assert.EndsWith(" ms", Panel.Get<string>("bake"));

        Tree.Show(DemoScenes.ById("basic_2d")!);
        Tick();
        Tree.Show(DemoScenes.ById("navmesh_2d")!); // starts with the ground of its file
        Tick(3);
        Assert.NotEqual(inPond, Map.GetClosestPoint(inPond));
        Assert.Equal("", Panel.Get<string>("bake") ?? "");
        Press("rebake");
        Assert.EndsWith(" ms", Panel.Get<string>("bake"));
        Assert.NotEqual(inPond, Map.GetClosestPoint(inPond));
    }

    [Fact]
    public void AClickSendsTheChasersThere()
    {
        var there = new Vector2(-100, 0);
        Click(World.Resource<CanvasView>().ToWindow.TransformPoint(there));
        Assert.True(Vector2.Distance(there, Read<LocalTransform2D>("target").Translation) < 0.01f);
        Assert.Equal(Read<LocalTransform2D>("target").Translation + Read<Chaser2D>("chaser3").Spot, Read<PathAgent2D>("chaser3").Target);
        Panel.Set("debug", false);
        Tick();
        Assert.False(Navigation.DebugDrawEnabled);
    }
}

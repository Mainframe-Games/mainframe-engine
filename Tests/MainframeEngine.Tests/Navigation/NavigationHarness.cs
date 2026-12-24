using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Navigation;

/// <summary>A headless tree with the 2D physics and navigation servers, stepped at a fixed 60 Hz.</summary>
internal sealed class NavigationHarness : IDisposable
{
    public const float Step = 1f / 60f;

    public NavigationHarness(bool physics = true)
    {
        var servers = new ServerRegistry();
        if (physics)
        {
            Physics = new PhysicsServer2D();
            servers.Register(Physics);
        }

        Navigation = new NavigationServer2D();
        servers.Register(Navigation);
        Tree = new SceneTree(servers);
    }

    public SceneTree Tree { get; }
    public PhysicsServer2D? Physics { get; }
    public NavigationServer2D Navigation { get; }
    public World World => Tree.World;

    public NavigationMap2D Map => Navigation.GetMap(Tree.Root.World2D);

    public void Run(int frames, float delta = Step)
    {
        var time = new GameTime { DeltaTime = delta };
        for (var i = 0; i < frames; i++)
            Tree.Tick(time);
    }

    /// <summary>An entity that paths lead over: a mesh.</summary>
    public Entity Area(NavigationPolygon mesh, Vector2 at = default) => World.Spawn(new LocalTransform2D(at), new WalkableArea2D(ResourceHandle.Of(mesh)));

    /// <summary>An entity that paths lead over: a grid, whose cells the test changes.</summary>
    public Entity Cells(int width, int height, float cell, out NavigationGridData cells, Vector2 at = default)
    {
        cells = new NavigationGridData { Region = new Rect2I(0, 0, width, height) };
        return World.Spawn(new LocalTransform2D(at), new WalkableGrid2D(ResourceHandle.Of(cells), new Vector2(cell)));
    }

    public void Dispose()
    {
        Tree.Shutdown();
        Tree.Servers.Dispose();
    }
}

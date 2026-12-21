using System.Numerics;
using MainframeEngine;

namespace Demo.Tests;

[Collection(nameof(SerialRmlUi))]
public sealed class ProceduralLocomotionSceneTests : IDisposable
{
    private readonly ServerRegistry _servers = new();
    private readonly SceneTree _tree;
    private uint _frame;

    public ProceduralLocomotionSceneTests()
    {
        _servers.Register(new PhysicsServer3D(new PhysicsSettings3D { MultiThreaded = false }));
        _tree = new SceneTree(_servers);
        _tree.ChangeScene(ProceduralLocomotionScene.Build());
    }

    public void Dispose()
    {
        _tree.Shutdown();
        _servers.Dispose();
    }

    private Node Scene => _tree.CurrentScene!;

    private void Tick(int frames = 1)
    {
        for (var i = 0; i < frames; i++)
            TestTime.Tick(_tree, ref _frame);
    }

    [Fact]
    public void EveryCharacterWalksItsRouteOnItsOwnFeet()
    {
        var names = new[] { "Walker", "Limper", "Runner", "Robot", "Climber" };
        var start = names.ToDictionary(n => n, n => Scene.GetNode<RouteWalker>(n).GlobalPosition);
        var climber = Scene.GetNode<RouteWalker>("Climber");
        var highest = 0f;
        for (var i = 0; i < 60 * 20; i++)
        {
            Tick();
            highest = MathF.Max(highest, climber.GlobalPosition.Y);
        }

        foreach (var name in names)
        {
            var body = Scene.GetNode<RouteWalker>(name);
            var legs = body.GetNode<ProceduralLocomotion3D>("Locomotion");
            Assert.Null(legs.ConfigurationWarning);
            Assert.NotNull(legs.Rig);
            Assert.True(body.Reached >= 1, $"{name} reached {body.Reached} points");
            Assert.True(Vector3.Distance(start[name], body.GlobalPosition) > 1f, $"{name} stayed at {body.GlobalPosition}");
        }

        Assert.Equal("limp", Scene.GetNode<ProceduralLocomotion3D>("Limper/Locomotion").CurrentStyle!.ResourceName);
        Assert.Equal("run", Scene.GetNode<ProceduralLocomotion3D>("Runner/Locomotion").CurrentStyle!.ResourceName);
        // Up the eight stairs to the landing (1.36 m); reaching its first point, it came down the far side.
        Assert.True(highest > 1.3f, $"the climber got no higher than {highest} m");
    }
}

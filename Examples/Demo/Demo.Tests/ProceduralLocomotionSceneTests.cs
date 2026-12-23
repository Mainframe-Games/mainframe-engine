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
        var names = new[] { "Walker", "Limper", "Runner", "Robot", "Climber", "Matcher" };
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

    // A ray at the character from 3 m to its left, at the given height.
    [Fact]
    public void TheMatcherPlaysTheWalkerDatabaseWhileTheWalkerDoesNot()
    {
        var matcher = Scene.GetNode<ProceduralLocomotion3D>("Matcher/Locomotion");
        var walker = Scene.GetNode<ProceduralLocomotion3D>("Walker/Locomotion");
        var matched = 0;
        var frames = new HashSet<int>();
        for (var i = 0; i < 60 * 8; i++)
        {
            Tick();
            if (matcher.IsMatching)
            {
                matched++;
                frames.Add(matcher.MatchedFrame);
            }

            Assert.False(walker.IsMatching);
        }

        Assert.NotNull(matcher.Database);
        Assert.True(matcher.Database!.FrameCount > 1000);
        Assert.True(matched > 60 * 4, $"matched {matched} of {60 * 8} frames");
        Assert.True(frames.Count > 100, $"played {frames.Count} frames"); // it plays through clips, not one frame
    }

    private ProceduralLocomotion3D? ShoveFromTheSide(string name, float height)
    {
        var body = Scene.GetNode<RouteWalker>(name);
        var left = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, -body.GlobalTransform.Basis.Z with { Y = 0f }));
        var from = body.GlobalPosition + Vector3.UnitY * height + left * 3f;
        return Scene.GetNode<Shover>("Shover").Shove(from, -left);
    }

    [Fact]
    public void AClickOnTheChestStaggersOrKnocksDownAndItGetsUp()
    {
        Tick(60 * 3);
        Assert.NotNull(Scene.GetNodeOrNull<PhysicalBoneSimulator3D>("Walker/Model/Armature/PhysicalBoneSimulator3D")); // built at run time
        var legs = ShoveFromTheSide("Walker", 1.35f);
        Assert.NotNull(legs);
        var reacted = false;
        for (var i = 0; i < 30; i++)
        {
            Tick();
            reacted |= legs.IsStaggering || legs.IsDown;
        }

        Assert.True(reacted, "the shove did nothing");
        Tick(60 * 12);
        Assert.False(legs.IsDown, "it never got up");
    }

    [Fact]
    public void AClickOnALegMakesItLimp()
    {
        Tick(60 * 3);
        var legs = ShoveFromTheSide("Climber", 0.4f);
        Assert.NotNull(legs);
        Tick(30);
        Assert.Equal("limp", legs.Style);
        Assert.True(legs.GetInjury(legs.HurtLeg) >= ProceduralLocomotion3D.LimpInjury);
    }
}

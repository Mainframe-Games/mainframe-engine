using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;
using Silk.NET.Input;

namespace Demo.Tests;

[Collection(nameof(SerialRmlUi))]
public sealed class ProceduralLocomotionSceneTests : IDisposable
{
    private readonly ServerRegistry _servers = new();
    private readonly SceneTree _tree;
    private uint _frame;

    public ProceduralLocomotionSceneTests()
    {
        _servers.Register(new PhysicsServer3D(new PhysicsSettings3D()));
        _tree = new SceneTree(_servers);
        _tree.Input.Map = ProjectSettings.Load(Path.Combine(AppContext.BaseDirectory, "project.mfproj")).Input;
        _tree.Root.SetSize(new Vector2(1280, 720));
        DemoSystems.AddTo(_tree);
        _tree.Show(DemoScenes.ById("procedural_locomotion")!);
    }

    public void Dispose()
    {
        _tree.Shutdown();
        _servers.Dispose();
    }

    private World World => _tree.World;

    private Walkers Walkers => World.Resource<Walkers>();

    private Entity this[string id] => World.Resource<SceneEntities>()[id];

    private Walker WalkerOf(string id) => World.Read<Walker>(this[id]);

    private Vector3 PlaceOf(string id) => World.Read<LocalTransform>(this[id]).Translation;

    private void Tick(int frames = 1)
    {
        for (var i = 0; i < frames; i++)
            TestTime.Tick(_tree, ref _frame);
    }

    [Fact]
    public void EveryCharacterWalksItsLoopOnItsOwnFeet()
    {
        var names = new[] { "walker", "limper", "runner", "robot", "climber", "matcher" };
        var start = names.ToDictionary(n => n, PlaceOf);
        var highest = 0f;
        for (var i = 0; i < 60 * 20; i++)
        {
            Tick();
            highest = MathF.Max(highest, PlaceOf("climber").Y);
        }

        foreach (var name in names)
        {
            Assert.NotNull(Walkers.RigOf(this[name]));
            var reached = World.Read<Patrol>(this[name]).Reached;
            Assert.True(reached >= 1, $"{name} reached {reached} points");
            Assert.True(Vector3.Distance(start[name], PlaceOf(name)) > 1f, $"{name} stayed at {PlaceOf(name)}");
        }

        // Up the eight stairs to the landing (1.36 m); reaching its first point, it came down the far side.
        Assert.True(highest > 1.3f, $"the climber got no higher than {highest} m");
    }

    [Fact]
    public void TheMatcherPlaysTheWalkerDatabaseWhileTheWalkerDoesNot()
    {
        var frames = new List<int>();
        for (var i = 0; i < 60 * 8; i++)
        {
            Tick();
            if (Walkers.MatchedFrameOf(this["matcher"]) is >= 0 and var frame)
                frames.Add(frame);
            Assert.Equal(-1, Walkers.MatchedFrameOf(this["walker"]));
        }

        Assert.True(frames.Count > 60 * 4, $"matched {frames.Count} of {60 * 8} frames");
        Assert.True(frames.Distinct().Count() > 100, $"played {frames.Distinct().Count()} frames"); // it plays through clips, not one frame
    }

    [Fact]
    public void TheWalkerWavesOnItsFirstLegAndSwingsItsArmsOnTheNext()
    {
        Tick(60);
        Assert.True(HandHeight() > 1.4f, $"the hand is at {HandHeight()} m");
        World.Get<Patrol>(this["walker"]).Loop = ResourceHandle.Of(new Loop { Points = [PlaceOf("walker") + new Vector3(0f, 0f, 20f)] }); // the next leg
        World.Get<Walker>(this["walker"]).Stop();
        Tick(120);
        Assert.True(HandHeight() < 1.1f, $"the hand is at {HandHeight()} m");

        float HandHeight()
        {
            var pose = World.Resource<Skeletons>().PoseOf(this["walkerModel/Armature"])!;
            return pose.GlobalOf(Walkers.RigOf(this["walker"])!.GetRigBone(HumanoidBone.RightHand)).Origin.Y;
        }
    }

    // A click on the character, from 3 m to its left.
    private void ClickOn(string id, float height)
    {
        var place = World.Read<LocalTransform>(this[id]);
        var aim = place.Translation + Vector3.UnitY * height;
        ref var camera = ref World.Get<LocalTransform>(this["camera"]);
        camera.Translation = aim + Vector3.Transform(new Vector3(-3f, 0f, 0f), place.Rotation);
        camera.Rotation = EntityBuild.Facing(camera.Translation, aim);
        Tick(); // seen from there
        var middle = _tree.Root.Size / 2f;
        _tree.PushInput(new InputEventMouseButton { Button = MouseButton.Left, Pressed = true, Position = middle });
        _tree.PushInput(new InputEventMouseButton { Button = MouseButton.Left, Pressed = false, Position = middle });
    }

    [Fact]
    public void AClickOnTheChestStaggersOrKnocksDownAndItGetsUp()
    {
        Tick(60 * 3);
        Assert.True(World.Has<Ragdoll>(this["walkerModel/Armature"]));
        ClickOn("walker", 1.35f);
        var reacted = false;
        for (var i = 0; i < 30; i++)
        {
            Tick();
            reacted |= WalkerOf("walker").IsStaggering || WalkerOf("walker").IsDown;
        }

        Assert.True(reacted, "the shove did nothing");
        Tick(60 * 12);
        Assert.False(WalkerOf("walker").IsDown, "it never got up");
    }

    [Fact]
    public void AClickOnALegMakesItLimp()
    {
        Tick(60 * 3);
        ClickOn("climber", 0.4f);
        Tick(30);
        Assert.True(MathF.Max(Walkers.InjuryOf(this["climber"], Foot.Left), Walkers.InjuryOf(this["climber"], Foot.Right)) >= ProceduralLocomotion3D.LimpInjury);
        Assert.Equal("limp", WalkerOf("climber").Style.Value);
    }
}

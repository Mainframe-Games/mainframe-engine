using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Nodes;
using MainframeEngine.Tests.Scene;

namespace MainframeEngine.Tests.Animation;

/// <summary>Spine skeletons of entities (docs/2d/spine-of-entities.md): the vertices of a <see cref="SpineNode"/>, clips, skins, events, shared exports, 0 B a frame.</summary>
public sealed class SpineFigureTests : IDisposable
{
    private const float Frame = 1f / 60f;

    private static readonly string s_folder = Path.Combine(AppContext.BaseDirectory, "Assets", "Models", "Spine", "SpineBoy");

    private readonly SceneTree _tree = new(new ServerRegistry());
    private readonly SpineModel _model = new() { Folder = s_folder };
    private readonly EventCursor<ClipEvent> _events;
    private readonly EventCursor<ClipFinished> _finished;

    public SpineFigureTests()
    {
        _tree.Servers.Register(new RenderServer(new SpineNodeTests.HeadlessRenderer()));
        _events = World.ReadEvents<ClipEvent>();
        _finished = World.ReadEvents<ClipFinished>();
    }

    private World World => _tree.World;

    private SpineFigures Figures => World.Resource<SpineFigures>();

    public void Dispose()
    {
        _events.Dispose();
        _finished.Dispose();
        _tree.Shutdown();
    }

    private void Tick(int frames = 1, float delta = Frame)
    {
        for (var i = 0; i < frames; i++)
            _tree.Tick(new GameTime { DeltaTime = delta });
    }

    private Entity Spawn(SpineFigure figure, Vector3 at = default) => World.Spawn(new LocalTransform(at), figure);

    private SpineFigure Of(string clip) => new(ResourceHandle.Of(_model), clip);

    private static void AssertSameVertices(SpineRenderer expected, SpineRenderer actual)
    {
        Assert.True(expected.PreparedVertexCount > 100);
        Assert.Equal(expected.PreparedVertexCount, actual.PreparedVertexCount);
        for (var i = 0; i < expected.PreparedVertexCount; i++)
        {
            Assert.True(Vector3.Distance(expected.PreparedWorldPosition(i), actual.PreparedWorldPosition(i)) < 1e-4f, $"vertex {i}");
            Assert.Equal(expected.PreparedAlpha(i), actual.PreparedAlpha(i));
            Assert.Equal(expected.PreparedShadowAlphaThreshold(i), actual.PreparedShadowAlphaThreshold(i));
        }
    }

    [Fact]
    public void AFigureHasTheVerticesOfTheNode()
    {
        using var node = new SpineNode(new SpineNodeTests.HeadlessRenderer(), new SpineFolder(s_folder))
        {
            Animation = "walk",
            SpineScale = 0.01f,
            ZSpacing = 0.02f,
            ShadowAlphaThreshold = 0.25f,
            Position = new Vector3(3, 1, 2),
            RotationDegrees = new Vector3(0, 40, 0),
        };
        node.SetAnimation("walk");
        node.FlipX(true);
        node.Transform.Decompose(out var position, out var rotation, out var scale);
        var entity = World.Spawn(new LocalTransform(position, rotation, scale), new SpineFigure(ResourceHandle.Of(SpineModel.From(node)), "walk") { Flipped = true });
        for (var i = 0; i < 100; i++)
        {
            Tick();
            node.Advance(new GameTime { DeltaTime = Frame });
            if (i % 9 == 0)
                AssertSameVertices(node.SpineRenderer!, Figures.RendererOf(entity)!);
        }
    }

    [Fact]
    public void AnotherNameStartsThatClipMixedIn()
    {
        var entity = Spawn(Of("idle"));
        Tick(30);
        ref var figure = ref World.Get<SpineFigure>(entity);
        Assert.InRange(figure.Position, 0.45f, 0.55f);
        (figure.Clip, figure.Blend) = ("run", 0.2f);
        Tick();
        var entry = Figures.StateOf(entity)!.GetTrack(0);
        Assert.Equal(("run", "idle", 0.2f), (entry.Animation.Name, entry.MixingFrom?.Animation.Name, entry.MixDuration));
        Tick(20);
        Assert.Null(entry.MixingFrom);
        World.Get<SpineFigure>(entity).Clip = default;
        Tick();
        Assert.Null(Figures.StateOf(entity)!.GetTrack(0));
    }

    [Fact]
    public void EventsAndTheEndOfAClipComeAsEventsOfTheWorld()
    {
        var walker = Spawn(Of("walk"));
        var jumper = Spawn(Of("jump") with { Loops = false, Next = "idle" });
        var steps = 0;
        var ends = new List<ClipFinished>();
        for (var i = 0; i < 180; i++)
        {
            Tick();
            foreach (ref readonly var e in _events.Read())
                steps += e == new ClipEvent(walker, "walk", "footstep") ? 1 : 0;
            foreach (ref readonly var e in _finished.Read())
                ends.Add(e);
        }

        Assert.InRange(steps, 4, 8); // two a second or so
        Assert.Equal([new ClipFinished(jumper, "jump")], ends);
        var after = World.Read<SpineFigure>(jumper);
        Assert.Equal(("idle", true, false), (after.Clip.Value, after.Loops, after.Finished));
    }

    [Fact]
    public void AClipAtItsEndStaysAndCanStartAgain()
    {
        var entity = Spawn(Of("jump") with { Loops = false });
        Tick(200);
        var end = World.Read<SpineFigure>(entity);
        Assert.True(end.Finished);
        World.Get<SpineFigure>(entity).Play("jump", loops: false);
        Tick();
        Assert.False(World.Read<SpineFigure>(entity).Finished);
        Assert.InRange(World.Read<SpineFigure>(entity).Position, 0f, 0.05f);

        World.Get<SpineFigure>(entity).Seek(end.Position - 0.01f);
        Tick();
        Assert.True(World.Read<SpineFigure>(entity).Finished);
    }

    [Fact]
    public void PausedHiddenAndASleepingGame()
    {
        var paused = Spawn(Of("walk") with { Paused = true });
        var hidden = Spawn(Of("walk") with { Visible = false });
        Tick(10);
        Assert.Equal(0f, World.Read<SpineFigure>(paused).Position);
        Assert.True(World.Read<SpineFigure>(hidden).Position > 0.1f);
        Assert.NotNull(Figures.RendererOf(paused));
        Assert.Null(Figures.RendererOf(hidden));
        Assert.True(Figures.HasCasters);

        _tree.Paused = true;
        var before = World.Read<SpineFigure>(hidden).Position;
        var late = Spawn(Of("run"));
        Tick(5);
        Assert.Equal(before, World.Read<SpineFigure>(hidden).Position);
        Assert.True(Figures.RendererOf(late)!.PreparedVertexCount > 0); // seen all the same
    }

    [Fact]
    public void ASystemTurnsABoneAfterTheAnimation()
    {
        var entity = Spawn(Of("idle"));
        Tick();
        var before = Figures.RendererOf(entity)!.PreparedBounds;
        _tree.Schedules.Add(new BoneLift.LiftSystem());
        Tick();
        Assert.True(Figures.RendererOf(entity)!.PreparedBounds.Min.Y > before.Max.Y);
    }

    [Fact]
    public void FiguresShareTheirExportUntilNobodyHasIt()
    {
        var one = Spawn(Of("walk"));
        Tick();
        var two = Spawn(World.Read<SpineFigure>(one)); // the slot number comes along
        Tick();
        Assert.NotSame(Figures.SkeletonOf(one), Figures.SkeletonOf(two));
        Assert.Same(Figures.SkeletonOf(one)!.Data, Figures.SkeletonOf(two)!.Data);
        Assert.Equal((1, 2), (Figures.ExportCount, Figures.Count));
        World.Despawn(one);
        World.Despawn(two);
        Tick(2);
        Assert.Equal((1, 0), (Figures.ExportCount, Figures.Count)); // for the next one
        Assert.False(Figures.Any);
        Tick(700);
        Assert.Equal(0, Figures.ExportCount);
    }

    [Fact]
    public void WhatIsNotThereIsSaidAndLeftOut()
    {
        var nowhere = Spawn(new SpineFigure(ResourceHandle.Of(new SpineModel { Folder = Path.Combine(s_folder, "Nowhere") }), "walk"));
        var lost = Spawn(Of("no such clip") with { Skin = "no such skin" });
        Tick(3);
        Assert.Null(Figures.SkeletonOf(nowhere));
        Assert.True(Figures.RendererOf(lost)!.PreparedVertexCount > 0); // as it was set up
    }

    [Fact]
    public void ACrowdOnTheWorkersAllocatesNothing()
    {
        string[] clips = ["walk", "run", "idle"];
        for (var i = 0; i < 60; i++)
            Spawn(Of(clips[i % 3]), new Vector3(i, 0, 0));
        Tick(200);
        Assert.Equal(0, AllocationGate.SmallestWindow(() => Tick()));
    }

    [Fact]
    public void ASceneOfNodesKeepsItsFigure()
    {
        var node = new MainframeEngine.Upgrade.SpineNode { Name = "Boy", Folder = s_folder, SpineScale = 0.005f, Billboard = BillboardMode.FixedY, CastShadows = false, Visible = false };
        var scene = MainframeEngine.Upgrade.NodeSceneConverter.Convert(node, out var problems);
        Assert.Empty(problems);
        using var world = new World();
        var figure = world.Read<SpineFigure>(EntityScene.Parse(scene!.ToJson(), "Boy").Spawn(world)["Boy"]);
        var model = figure.Model.Value!;
        Assert.Equal((s_folder, 0.005f, BillboardMode.FixedY, false), (model.Folder, model.Scale, model.Billboard, model.CastsShadows));
        Assert.Equal((SpineExport.Load(s_folder).Data!.Animations.Items[0].Name, false, true), (figure.Clip.Value, figure.Visible, figure.Loops)); // the node plays its first one
    }

    // On the 2D canvas

    [Fact]
    public void OnTheCanvasItHasTheVerticesOfASpineSprite()
    {
        using var canvas = new CanvasServer(_tree, () => new Vector2(1000, 1000));
        _tree.Root.SetSize(new Vector2(1000, 1000));
        var data = new SpineSkeletonDataResource
        {
            AtlasRes = Path.Combine(s_folder, "spineboy-pro.atlas"),
            SkeletonFileRes = Path.Combine(s_folder, "spineboy-pro.json"),
            DefaultMix = 0.1f,
        };
        var sprite = new SpineSprite { SkeletonDataRes = data, Position = new Vector2(500, 800) };
        _tree.Root.AddChild(sprite);
        sprite.AnimationState!.SetAnimation(0, "walk", true);
        void Draw(int frames)
        {
            for (var i = 0; i < frames; i++)
            {
                Tick();
                canvas.Process(new GameTime { DeltaTime = Frame });
            }
        }

        Draw(20);
        var expected = canvas.Frame.Vertices.ToArray();
        var hand = sprite.GetGlobalBoneTransform("front-fist").Origin;
        Assert.True(expected.Length > 100);
        var figure = new SpineFigure(ResourceHandle.Of(SpineModel.From(sprite)), "walk");
        sprite.Free();
        var entity = World.Spawn(new LocalTransform2D(new Vector2(500, 800)), figure);
        Draw(20);
        var actual = canvas.Frame.Vertices.ToArray();
        Assert.Equal(expected.Length, actual.Length);
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.True(Vector2.Distance(expected[i].Position, actual[i].Position) < 1e-2f, $"{i}: {expected[i].Position} {actual[i].Position}");
            Assert.Equal((expected[i].Uv, expected[i].Color), (actual[i].Uv, actual[i].Color));
        }

        Assert.True(Vector2.Distance(hand, Figures.PlaceOnCanvas(entity, "front-fist")!.Value.Origin) < 1e-2f);
        Assert.Null(Figures.PlaceOnCanvas(entity, "tail"));

        Assert.Equal(0, AllocationGate.SmallestWindow(() => Draw(1)));
        World.Get<SpineFigure>(entity).Visible = false;
        Draw(1);
        Assert.Equal(0, canvas.Frame.VertexCount);
        World.Despawn(entity);
        Draw(1);
    }
}

internal static partial class BoneLift
{
    [System(Schedule.PostUpdate)]
    private static void Lift(Entity entity, in SpineFigure figure, Res<SpineFigures> figures) => figures.Value.SkeletonOf(entity)!.RootBone.Pose.Y = 1000f;
}

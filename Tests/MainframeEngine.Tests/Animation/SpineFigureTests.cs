using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Scene;
using Spine;

namespace MainframeEngine.Tests.Animation;

/// <summary>Spine skeletons of entities (docs/2d/spine.md): poses, vertices, clips, skins, events, shared exports, 0 B a frame.</summary>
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
        _tree.Servers.Register(new RenderServer(new HeadlessRenderer()));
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

    private SpineRenderer VerticesOf(Entity entity) => Figures.RendererOf(entity)!;

    [Fact]
    public void AFigureIsPosedInTheOrderThatSpineAsksFor()
    {
        var entity = Spawn(Of("walk"));
        Tick(20);

        var actual = Figures.SkeletonOf(entity)!;
        var expected = new Spine.Skeleton(actual.Data);
        expected.SetSkin(actual.Data.DefaultSkin);
        var state = new AnimationState(new AnimationStateData(actual.Data));
        state.SetAnimation(0, "walk", true);
        for (var i = 0; i < 20; i++)
        {
            state.Update(Frame);
            state.Apply(expected);
            expected.Update(Frame);
            expected.UpdateWorldTransform(Spine.Physics.None);
        }

        foreach (var name in new[] { "front-foot", "rear-foot", "head" }) // where they are in this frame, not in the last one
        {
            var (bone, other) = (expected.FindBone(name).AppliedPose, actual.FindBone(name).AppliedPose);
            Assert.Equal((bone.WorldX, bone.WorldY), (other.WorldX, other.WorldY));
        }
    }

    [Theory]
    [InlineData(0.5f)]
    [InlineData(0.005f)]
    [InlineData(-0.0045f)]
    public void TheScaleIsNotInThePose(float scale)
    {
        // Spine's IK has absolute epsilons: a skeleton that was itself scaled to metres had another pose.
        var one = Spawn(new SpineFigure(ResourceHandle.Of(new SpineModel { Folder = s_folder, Scale = MathF.Sign(scale) }), "walk"));
        var scaled = Spawn(new SpineFigure(ResourceHandle.Of(new SpineModel { Folder = s_folder, Scale = scale }), "walk"));
        Tick(20);
        Assert.Equal((1f, MathF.Sign(scale)), (Figures.SkeletonOf(scaled)!.ScaleX, Figures.SkeletonOf(scaled)!.ScaleY));
        var (expected, actual) = (VerticesOf(one), VerticesOf(scaled));
        Assert.True(expected.PreparedVertexCount > 100);
        Assert.Equal(expected.PreparedVertexCount, actual.PreparedVertexCount);
        for (var i = 0; i < expected.PreparedVertexCount; i++)
        {
            var (a, b) = (expected.PreparedWorldPosition(i), actual.PreparedWorldPosition(i));
            Assert.True(Vector2.Distance(new Vector2(a.X, a.Y) * MathF.Abs(scale), new Vector2(b.X, b.Y)) < 0.1f * MathF.Abs(scale), $"vertex {i}: {a} {b}");
            Assert.Equal(a.Z, b.Z); // the distance between slots is in metres
        }
    }

    [Fact]
    public void AFigureStandsAtItsPlaceAndIsMirroredWhereItStands()
    {
        var plain = Spawn(Of("walk"));
        var place = new LocalTransform(new Vector3(3, 1, 2), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.7f), new Vector3(2f));
        var placed = World.Spawn(place, Of("walk"));
        var flipped = Spawn(Of("walk") with { Flipped = true });
        Tick(10);
        var (a, b, c) = (VerticesOf(plain), VerticesOf(placed), VerticesOf(flipped));
        for (var i = 0; i < a.PreparedVertexCount; i++)
        {
            var at = a.PreparedWorldPosition(i);
            Assert.True(Vector3.Distance(place.Translation + Vector3.Transform(at * 2f, place.Rotation), b.PreparedWorldPosition(i)) < 1e-3f, $"vertex {i}");
            Assert.True(Vector3.Distance(at with { X = -at.X }, c.PreparedWorldPosition(i)) < 1e-3f, $"mirrored vertex {i}");
        }
    }

    [Theory]
    [InlineData(SpineModel.DefaultShadowAlphaThreshold, 0.5f)]
    [InlineData(0f, 0f)] // the whole triangles
    [InlineData(0.8f, 0.8f)]
    [InlineData(-1f, 0f)]
    [InlineData(float.NaN, 0f)]
    public void EachVertexHasWhatItsShadowIsTestedWith(float threshold, float expected)
    {
        // A shadow map leaves out where the alpha of the atlas times that of the vertex is below the threshold: who fades out loses the shadow.
        var model = ResourceHandle.Of(new SpineModel { Folder = s_folder, ShadowAlphaThreshold = threshold });
        var solid = VerticesOf(SpawnAndTick(new SpineFigure(model, "idle")));
        var faint = VerticesOf(SpawnAndTick(new SpineFigure(model, "idle") { Color = new(1f, 1f, 1f, 0.25f) }));
        Assert.Equal(1f, solid.PreparedAlpha(0));
        for (var i = 0; i < solid.PreparedVertexCount; i++)
        {
            Assert.Equal((expected, expected), (solid.PreparedShadowAlphaThreshold(i), faint.PreparedShadowAlphaThreshold(i)));
            Assert.Equal(solid.PreparedAlpha(i) * 0.25f, faint.PreparedAlpha(i), 5);
        }
    }

    private Entity SpawnAndTick(SpineFigure figure)
    {
        var entity = Spawn(figure);
        Tick();
        return entity;
    }

    [Fact]
    public void TheVerticesGrowWithThePoseAndThePagesLetGoOfTheirPixels()
    {
        var entity = SpawnAndTick(Of("idle"));
        var needed = VerticesOf(entity).PreparedVertexCount;
        var pages = new SpineTextureLoader();
        SpineContent.ReadAtlas(new SpineFolder(s_folder).AtlasPath, pages);
        Assert.All(pages.VkImageData, page => Assert.NotEmpty(page.Pixels));
        using var atlas = new SpineAtlasTextures(new HeadlessRenderer(), pages, premultiplied: true, shadows: null);
        Assert.NotEmpty(pages.VkImageData);
        Assert.All(pages.VkImageData, page => Assert.True(page is { Pixels.Length: 0, Width: > 0, Height: > 0 }));

        using var small = new SpineRenderer(new HeadlessRenderer(), Figures.SkeletonOf(entity)!, atlas, initialVertexCapacity: 16);
        small.BuildVertices(0.01f, Matrix4x4.Identity);
        Assert.Equal(needed, small.PreparedVertexCount);
        Assert.True(small.VertexCapacity >= needed);
    }

    [Fact]
    public void AnotherTrackPlaysOverTheClip()
    {
        var entity = SpawnAndTick(Of("walk"));
        var aim = Figures.StateOf(entity)!.SetAnimation(1, "aim", true);
        Tick(5);
        Assert.Equal("walk", Figures.StateOf(entity)!.GetTrack(0).Animation.Name);
        Assert.Same(aim, Figures.StateOf(entity)!.GetTrack(1));
        Assert.True(aim.TrackTime > 0f);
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
    public void OnTheCanvasItStandsWithItsHeadUp()
    {
        using var canvas = new CanvasServer(_tree, () => new Vector2(1000, 1000));
        _tree.Root.SetSize(new Vector2(1000, 1000));
        var model = new SpineModel { Data = SpineBoy(), Scale = 0.5f, Physics = Spine.Physics.Update };
        var at = new Vector2(500, 800);
        var entity = World.Spawn(new LocalTransform2D(at), new SpineFigure(ResourceHandle.Of(model), "walk"));
        void Draw(int frames)
        {
            for (var i = 0; i < frames; i++)
            {
                Tick();
                canvas.Process(new GameTime { DeltaTime = Frame });
            }
        }

        Draw(20);
        var drawn = canvas.Frame.Vertices.ToArray();
        Assert.True(drawn.Length > 100);
        var bone = Figures.SkeletonOf(entity)!.FindBone("front-fist").AppliedPose; // Spine's Y goes up
        var hand = Figures.PlaceOnCanvas(entity, "front-fist")!.Value.Origin;
        Assert.True(Vector2.Distance(at + new Vector2(bone.WorldX, -bone.WorldY) * 0.5f, hand) < 1e-2f, $"{hand}");
        var (head, foot) = (Figures.PlaceOnCanvas(entity, "head")!.Value.Origin.Y, Figures.PlaceOnCanvas(entity, "front-foot")!.Value.Origin.Y);
        Assert.True(head < foot - 100f, $"head {head} foot {foot}");
        Assert.InRange(drawn.Min(v => v.Position.Y), head - 250f, head); // and so are the triangles
        Assert.InRange(drawn.Max(v => v.Position.Y), foot, at.Y + 30f);
        Assert.Null(Figures.PlaceOnCanvas(entity, "tail"));

        Assert.Equal(0, AllocationGate.SmallestWindow(() => Draw(1)));
        World.Get<SpineFigure>(entity).Visible = false;
        Draw(1);
        Assert.Equal(0, canvas.Frame.VertexCount);
        World.Despawn(entity);
        Draw(1);
    }

    [Fact]
    public void AnExportByItsFilesHasItsMixes()
    {
        var data = SpineBoy();
        var (walk, run) = (data.SkeletonData.FindAnimation("walk"), data.SkeletonData.FindAnimation("run"));
        Assert.Equal((0.3f, 0.1f), (data.AnimationStateData.GetMix(walk, run), data.AnimationStateData.GetMix(run, walk)));

        var mixes = Figures.StateOf(SpawnAndTick(new SpineFigure(ResourceHandle.Of(new SpineModel { Data = data }), "walk")))!.Data;
        Assert.Equal((0.3f, 0.1f), (Mix(mixes, "walk", "run"), Mix(mixes, "run", "walk")));

        static float Mix(AnimationStateData mixes, string from, string to) =>
            mixes.GetMix(mixes.SkeletonData.FindAnimation(from), mixes.SkeletonData.FindAnimation(to));
    }

    private static SpineSkeletonDataResource SpineBoy() => new()
    {
        AtlasRes = Path.Combine(s_folder, "spineboy-pro.atlas"),
        SkeletonFileRes = Path.Combine(s_folder, "spineboy-pro.json"),
        DefaultMix = 0.1f,
        AnimationMixes = [new SpineAnimationMix { From = "walk", To = "run", Mix = 0.3f }],
    };
}

internal static partial class BoneLift
{
    [System(Schedule.PostUpdate)]
    private static void Lift(Entity entity, in SpineFigure figure, Res<SpineFigures> figures) => figures.Value.SkeletonOf(entity)!.RootBone.Pose.Y = 1000f;
}

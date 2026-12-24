using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Scene;

namespace MainframeEngine.Tests.UI;

/// <summary>Markers of entities on a page (docs/ui/ui-of-entities.md#markers, ADR 0254): where they go, when they are seen, and what a frame costs.</summary>
[Collection(nameof(SerialRmlUi))]
public sealed class UiMarkerTests : IDisposable
{
    private readonly UiTestTree _ui = new(viewport: new Vector2(800, 600));
    private readonly Entity _page;
    private readonly Entity _eye;

    // The camera is 10 m in front of the origin.
    public UiMarkerTests()
    {
        _ui.Servers.Register(new PhysicsServer3D(new PhysicsSettings3D()));
        _ui.Tree.Root.SetSize(new Vector2(800, 600));
        _eye = World.Spawn(At(0, 10), new CameraView { Fov = 60f });
        _page = World.Spawn(new UiPage(UiMarkerHost.DefaultSource) { AutoFocus = false, ScaleMode = UiScaleMode.Pixels }, new MarkerBoard());
    }

    private World World => _ui.Tree.World;

    private MarkerRows Shown => World.UiPages.MarkersOf(_page)!;

    private IReadOnlyList<MarkerRow> Rows => Shown.Rows;

    public void Dispose() => _ui.Dispose();

    private static LocalTransform At(float x, float z) => new(new Vector3(x, 0, z));

    private Entity Add(string text, Vector3 at, MarkerStyle? style = null) =>
        World.Spawn(new LocalTransform(at), new UiMarker(text, style is null ? default : ResourceHandle.Of(style)) { Offset = Vector3.Zero });

    private MarkerRow Row(string text) => Rows.Single(r => r.Text == text);

    private bool IsOccluded(string text) => Shown.Markers.Single(m => m.Look.Text == text).IsOccluded;

    [Fact]
    public void AMarkerIsARowOfThePage()
    {
        var nell = Add("Nell", Vector3.Zero, new MarkerStyle { ScreenOffset = new Vector2(0, -10) });
        World.Get<UiMarker>(nell).Value = 0.5f;
        Add("Gate", new Vector3(0, 0, -5), new MarkerStyle { Kind = "waypoint" });
        _ui.Tick(3);
        Assert.Equal([("Gate", "waypoint", 15f), ("Nell", "nameplate", 10f)], Rows.Select(static r => (r.Text, r.Kind, r.Distance)));
        var row = Row("Nell");
        Assert.True(row.Visible);
        Assert.Equal((400f, 290f, 0.5f), (MathF.Round(row.X), MathF.Round(row.Y), row.Value)); // 10 dp up at a dp ratio of 1
        Assert.NotNull(World.UiPages.ViewOf(_page)!.QuerySelector(".waypoint")); // the engine's document drew the row

        World.Resource<LabelTexts>()[nell] = "Nell (2)";
        _ui.Tick();
        Assert.Equal("Nell (2)", Rows[1].Text);
        World.Get<UiMarker>(nell).Visible = false;
        _ui.Tick();
        Assert.Equal("Gate", Assert.Single(Rows).Text);
    }

    [Fact]
    public void AMarkerIsAboveAHeadUnlessItSaysWhere()
    {
        World.Spawn(At(0, 0), new UiMarker("Guard"));
        _ui.Tick(3);
        Assert.Equal(196f, Row("Guard").Y, 1f); // 2 m up, 52 pixels each
    }

    [Fact]
    public void DistanceHidesFadesAndScales()
    {
        Add("Far", new Vector3(0, 0, -45), new MarkerStyle { MaxDistance = 50, FadeDistance = 10 });     // 55 m: hidden
        Add("Fading", new Vector3(0, 0, -35), new MarkerStyle { MaxDistance = 50, FadeDistance = 10 });  // 45 m: half faded
        Add("Scaled", new Vector3(0, 0, -10), new MarkerStyle { ScaleWithDistance = true, ReferenceDistance = 10, MinScale = 0.3f }); // 20 m
        Add("Tiny", new Vector3(0, 0, -40), new MarkerStyle { ScaleWithDistance = true, MinScale = 0.3f }); // 50 m: clamped
        _ui.Tick(3);

        Assert.False(Row("Far").Visible);
        Assert.Equal(0.5f, Row("Fading").Opacity, 3);
        Assert.Equal(0.5f, Row("Scaled").Scale, 3);
        Assert.Equal(0.3f, Row("Tiny").Scale, 3);
    }

    [Fact]
    public void OffscreenMarkersHideOrClampToTheEdgeWithAnAngle()
    {
        var clamped = new MarkerStyle { Offscreen = MarkerOffscreen.ClampToEdge, EdgeMargin = 20 };
        Add("Hidden", new Vector3(30, 0, 0));
        Add("Right", new Vector3(30, 0, 0), clamped);
        Add("Behind", new Vector3(0, -1, 30), clamped);
        _ui.Tick(3);

        Assert.False(Row("Hidden").Visible);
        var right = Row("Right");
        Assert.True(right.Visible && right.Edge);
        Assert.Equal(780, right.X, 1);
        Assert.Equal(300, right.Y, 1);
        Assert.Equal(0, right.Angle, 1);

        // Behind the camera and below it: clamped to the bottom edge, the arrow pointing down.
        var behind = Row("Behind");
        Assert.True(behind.Visible && behind.Edge);
        Assert.Equal(580, behind.Y, 1);
        Assert.Equal(90, behind.Angle, 1);
    }

    [Fact]
    public void RowsAreFarthestFirstSoThatNearOnesAreOnTop()
    {
        var near = Add("Near", new Vector3(0, 0, 5));
        Add("Mid", new Vector3(0, 0, 0));
        Add("Far", new Vector3(0, 0, -5));
        _ui.Tick(3);
        Assert.Equal(["Far", "Mid", "Near"], Rows.Select(static r => r.Text));
        World.Get<LocalTransform>(near).Translation.Z = 20; // behind the camera
        _ui.Tick();
        Assert.False(Row("Near").Visible);
        World.Despawn(near);
        _ui.Tick();
        Assert.Equal(["Far", "Mid"], Rows.Select(static r => r.Text));
    }

    [Fact]
    public void AMarkerFadesBehindABodyButNotBehindItsOwn()
    {
        World.Get<MarkerBoard>(_page).OcclusionFadeSeconds = 0.1f;
        var seen = new MarkerStyle { Occlusion = MarkerOcclusion.Physics };
        var box = new BoxShape3D();
        Add("Hidden", new Vector3(-2, 0, 0), seen);
        var own = Add("Own", new Vector3(2, 0, 0), seen); // inside its body
        World.Add(own, new Body3D(BodyMode.Static));
        World.Add(own, new Collider3D(box));
        var guard = World.Spawn(At(5, 0), default(GlobalTransform), new Body3D(BodyMode.Static), new Collider3D(box));
        World.Add(Add("Head", Vector3.Zero, seen), new Parent(guard));
        _ui.Tick(10);
        Assert.All(Rows, static r => Assert.Equal((true, 1f), (r.Visible, r.Opacity)));

        var wall = World.Spawn(At(-1, 5), new Body3D(BodyMode.Static), new Collider3D(box));
        _ui.Tick(3);
        Assert.True(IsOccluded("Hidden"));
        Assert.True(Row("Hidden").Opacity is > 0f and < 1f, $"{Row("Hidden").Opacity}");
        _ui.Tick(10);
        Assert.False(Row("Hidden").Visible); // faded out
        Assert.Equal((false, 1f, false, 1f), (IsOccluded("Own"), Row("Own").Opacity, IsOccluded("Head"), Row("Head").Opacity));

        World.Despawn(wall); // fades back in
        _ui.Tick(10);
        Assert.False(IsOccluded("Hidden"));
        Assert.Equal((true, 1f), (Row("Hidden").Visible, Row("Hidden").Opacity));
    }

    [Fact]
    public void SteadyFramesMoveTheRowsWithoutRebuildingThem()
    {
        World.Get<MarkerBoard>(_page).ContentRefreshSeconds = 1f;
        var a = Add("A", new Vector3(-1, 0, 0));
        Add("B", new Vector3(1, 0, 0));
        _ui.Tick(3);
        var rebuilds = Shown.Rebuilds;
        var x = Row("A").X;

        World.Get<LocalTransform>(_eye).Translation.X = 0.5f; // positions only
        _ui.Tick();
        Assert.Equal(rebuilds, Shown.Rebuilds);
        Assert.True(Row("A").X < x - 1, $"{Row("A").X} vs {x}");
        _ui.Tick(30);
        Assert.InRange(Shown.Rebuilds - rebuilds, 0, 1);

        World.Get<UiMarker>(a).Text = "Renamed"; // content: rebuilt at once
        _ui.Tick();
        Assert.Contains(Rows, static r => r.Text == "Renamed");
    }

    [Fact]
    public void AHundredMovingMarkersAllocateNothing()
    {
        static MarkerStyle Style(string kind) => new() { Kind = kind, Offscreen = MarkerOffscreen.ClampToEdge, ScaleWithDistance = true };
        MarkerStyle[] styles = [Style("nameplate"), Style("health"), Style("prompt"), Style("waypoint")];
        for (var i = 0; i < 100; i++)
            Add($"M{i}", new Vector3(i % 10 - 5, i / 10 - 5, -i * 0.3f), styles[i % 4]);
        _ui.Tick(5);
        var view = World.UiPages.ViewOf(_page)!;
        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            World.Get<LocalTransform>(_eye).Translation.X += 0.01f;
            view.PrepareFrame();
        }));
        Assert.Equal(100, Rows.Count);
    }
}

using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Scene;

namespace MainframeEngine.Tests.UI;

/// <summary>Markers of entities on a page (docs/ui/ui-of-entities.md#markers). Where they go is <see cref="UiMarkerTests"/>' matter: it is the same code.</summary>
[Collection(nameof(SerialRmlUi))]
public sealed class EntityMarkerTests : IDisposable
{
    private readonly UiTestTree _ui = new(viewport: new Vector2(800, 600));
    private readonly Entity _page;
    private readonly Entity _eye;

    public EntityMarkerTests()
    {
        _ui.Servers.Register(new PhysicsServer3D(new PhysicsSettings3D()));
        _ui.Tree.Root.SetSize(new Vector2(800, 600));
        _eye = World.Spawn(At(0, 10), new CameraView { Fov = 60f });
        _page = World.Spawn(new UiPage(UiMarkerHost.DefaultSource) { AutoFocus = false, ScaleMode = UiScaleMode.Pixels }, new MarkerBoard());
    }

    private World World => _ui.Tree.World;

    private IReadOnlyList<MarkerRow> Rows => World.UiPages.MarkersOf(_page)!.Rows;

    public void Dispose() => _ui.Dispose();

    private static LocalTransform At(float x, float z) => new(new Vector3(x, 0, z));

    [Fact]
    public void AMarkerIsARowOfThePage()
    {
        var nell = World.Spawn(At(0, 0), new UiMarker("Nell") { Offset = Vector3.Zero, Value = 0.5f });
        World.Spawn(At(0, -5), new UiMarker("Gate", ResourceHandle.Of(new MarkerStyle { Kind = "waypoint" })) { Offset = Vector3.Zero });
        _ui.Tick(3);
        Assert.Equal([("Gate", "waypoint", 15f), ("Nell", "nameplate", 10f)], Rows.Select(static r => (r.Text, r.Kind, r.Distance))); // the far one below the near one
        Assert.Equal((400f, 300f, 0.5f), (MathF.Round(Rows[1].X), MathF.Round(Rows[1].Y), Rows[1].Value));
        Assert.NotNull(World.UiPages.ViewOf(_page)!.QuerySelector(".waypoint"));

        World.Resource<LabelTexts>()[nell] = "Nell (2)";
        _ui.Tick();
        Assert.Equal("Nell (2)", Rows[1].Text);
        World.Get<UiMarker>(nell).Visible = false;
        _ui.Tick();
        Assert.Equal("Gate", Assert.Single(Rows).Text);
    }

    [Fact]
    public void ItsOwnBodyDoesNotHideAMarkerButAnotherDoes()
    {
        var style = ResourceHandle.Of(new MarkerStyle { Occlusion = MarkerOcclusion.Physics });
        var box = new BoxShape3D();
        World.Spawn(At(3, 0), new Body3D(BodyMode.Static), new Collider3D(box), new UiMarker("Free", style) { Offset = Vector3.Zero });
        var guard = World.Spawn(At(-3, 0), default(GlobalTransform), new Body3D(BodyMode.Static), new Collider3D(box));
        World.Spawn(At(0, 0), default(GlobalTransform), new Parent(guard), new UiMarker("Head", style) { Offset = Vector3.Zero });
        World.Spawn(At(0, 3), new Body3D(BodyMode.Static), new Collider3D(box));
        World.Spawn(At(0, 0), new UiMarker("Hidden", style) { Offset = Vector3.Zero });
        _ui.Tick(30);
        Assert.Equal([("Free", true), ("Head", true), ("Hidden", false)], Rows.Select(static r => (r.Text, r.Visible)).OrderBy(static r => r.Text));
    }

    [Fact]
    public void AHundredMarkersAllocateNothing()
    {
        for (var i = 0; i < 100; i++)
            World.Spawn(At(i % 10 - 5, -i * 0.3f), new UiMarker("Npc"));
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

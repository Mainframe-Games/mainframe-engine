using System.Numerics;
using MainframeEngine.Ecs;
using Silk.NET.Input;

namespace MainframeEngine.Tests.UI;

/// <summary>Pages of entities on panels in the world (docs/ui/ui-of-entities.md#panels, ADRs 0252, 0253): their contexts, when they are drawn, and input, without a renderer.</summary>
[Collection(nameof(SerialRmlUi))]
public sealed class UiPanelTests : IDisposable
{
    private const float PixelsPerMetre = 51.96f; // of the screen, 10 m from the camera

    private readonly UiTestTree _ui = new(viewport: new Vector2(800, 600));
    private readonly StringName _source;

    public UiPanelTests()
    {
        _ui.Servers.Register(new PhysicsServer3D(new PhysicsSettings3D()));
        _ui.Tree.Root.SetSize(new Vector2(800, 600));
        World.Spawn(new LocalTransform(new Vector3(0, 0, 10)), new CameraView { Fov = 60f });
        _source = _ui.Write("UI/terminal.rml",
            UiTestTree.Page("<button id=\"btn\" action=\"open\" value=\"gate\">{{ label }}</button><input id=\"field\" type=\"text\" value=\"\"/>", "data-model=\"page\""));
    }

    private World World => _ui.Tree.World;

    public void Dispose() => _ui.Dispose();

    private static UiPanel Settings => new(new Vector2I(400, 300)) { PixelSize = 0.01f, MaxInteractDistance = 20f };

    // 400 by 300 pixels on 4 by 3 m, facing the camera.
    private Entity Panel(Vector3 at = default, UiPanel? panel = null)
    {
        var entity = World.Spawn(new LocalTransform(at), new UiPage(_source), panel ?? Settings);
        World.UiPages[entity].Set("label", "Go");
        return entity;
    }

    private PanelHost HostOf(Entity entity) => (PanelHost)World.UiPages.ViewOf(entity)!.Host!;

    private int RendersOf(Entity entity) => HostOf(entity).Target.Renders;

    private UiElement Element(Entity entity, string id) => World.UiPages.ViewOf(entity)!.GetElementById(id)!;

    // Where a pixel of a panel at the origin is on the screen.
    private static Vector2 Screen(float x, float y) => new(400f + (x - 200f) * 0.01f * PixelsPerMetre, 300f + (y - 150f) * 0.01f * PixelsPerMetre);

    private void Click(Vector2 at)
    {
        _ui.Move(at.X, at.Y);
        _ui.Button(MouseButton.Left, true, at.X, at.Y);
        _ui.Button(MouseButton.Left, false, at.X, at.Y);
        _ui.Tick();
    }

    // As of now, not of the last frame.
    private Entity PointedAt => (_ui.Server.PanelUnderPointer?.Owner as EntityPanel)?.Entity ?? default;

    private Entity Focused => (_ui.Server.PanelInFocus?.Owner as EntityPanel)?.Entity ?? default;

    [Fact]
    public void APageOnAPanelIsShownByAMeshOfItsEntity()
    {
        var panel = Panel();
        _ui.Tick(2);
        Assert.Equal("Go", Element(panel, "btn").InnerRml);
        Assert.Empty(_ui.Server.Screens);
        Assert.True(RendersOf(panel) > 0);
        var mesh = World.Read<MeshInstance>(panel);
        Assert.Equal(new Vector2(4, 3), Assert.IsType<QuadMesh>(mesh.Mesh.Value).Size);
        Assert.NotNull(Assert.IsType<StandardMaterial3D>(mesh.Material.Value).EmissionTexture);

        World.Remove<UiPanel>(panel); // over the game from now on
        _ui.Tick(2);
        Assert.False(World.Has<MeshInstance>(panel));
        Assert.Single(_ui.Server.Screens);
        Assert.Equal("Go", Element(panel, "btn").InnerRml);
        Assert.Null(mesh.Mesh.Value); // let go of
    }

    [Fact]
    public void AMeshOfItsOwnShowsThePanel()
    {
        var box = ResourceHandle.Of<Mesh>(new BoxMesh());
        var panel = Panel();
        World.Add(panel, new MeshInstance(box) { CastsShadows = false });
        _ui.Tick(2);
        var mesh = World.Read<MeshInstance>(panel);
        Assert.Equal((box, false), (mesh.Mesh, mesh.CastsShadows));
        Assert.NotNull(mesh.Material.Value);
        World.Remove<UiPage>(panel);
        _ui.Tick();
        Assert.Equal((box, null), (World.Read<MeshInstance>(panel).Mesh, World.Read<MeshInstance>(panel).Material.Value));
    }

    [Fact]
    public void EachPanelIsOnItsOwn()
    {
        var a = Panel();
        var b = Panel(new Vector3(5, 0, 0));
        World.UiPages[b].Set("label", "Stop"); // the model has the same name
        _ui.Tick(2);
        Assert.NotSame(HostOf(a).Context, HostOf(b).Context);
        Assert.Equal(("Go", "Stop"), (Element(a, "btn").InnerRml, Element(b, "btn").InnerRml));
        World.Despawn(b);
        _ui.Tick();
        Assert.Null(World.UiPages.ViewOf(b));
        Assert.Equal("Go", Element(a, "btn").InnerRml);
    }

    [Fact]
    public void RaysMapToPixelsOfTurnedAndScaledPanels()
    {
        var entity = Panel();
        World.Get<LocalTransform>(entity) = new LocalTransform(new Vector3(1, 2, 3), Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2), new Vector3(2)); // faces +X, 8 × 6 m
        _ui.Tick(2);
        var panel = HostOf(entity);

        Assert.True(panel.TryRayToPlane(new Vector3(11, 2, 3), -Vector3.UnitX, true, out var centre, out var distance));
        Assert.Equal(200, centre.X, 2);
        Assert.Equal(150, centre.Y, 2);
        Assert.Equal(10, distance, 3);

        // 2 m along the quad's right (world -Z) and 1.5 m up: a quarter of the width and height from the centre.
        Assert.True(panel.TryRayToPlane(new Vector3(11, 3.5f, 1), -Vector3.UnitX, true, out var corner, out _));
        Assert.Equal(300, corner.X, 2);
        Assert.Equal(75, corner.Y, 2);

        Assert.False(panel.TryRayToPlane(new Vector3(11, 9, 3), -Vector3.UnitX, true, out _, out _)); // above the quad
        Assert.False(panel.TryRayToPlane(new Vector3(-9, 2, 3), Vector3.UnitX, true, out _, out _));  // from behind
        Assert.False(panel.TryRayToPlane(new Vector3(11, 2, 3), Vector3.UnitX, true, out _, out _));  // away from it
    }

    [Fact]
    public void RaysMapThroughTheTextureCoordinatesOfAMesh()
    {
        // A 2 m strip facing +Z: a flat left half (x −1..1) and a right half bent 45° back (x 1..2, z 0..−1); UV u runs
        // 0 → 0.5 → 1 along it, v 0 at the top.
        var mesh = new ArrayMesh();
        mesh.AddSurface(
            [new(-1, -1, 0), new(1, -1, 0), new(1, 1, 0), new(-1, 1, 0), new(2, -1, -1), new(2, 1, -1)],
            [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
            [new(0, 1), new(0.5f, 1), new(0.5f, 0), new(0, 0), new(1, 1), new(1, 0)],
            [0, 1, 2, 0, 2, 3, 1, 4, 5, 1, 5, 2]);
        var entity = Panel(new Vector3(0, 0, -1));
        World.Add(entity, new MeshInstance(ResourceHandle.Of<Mesh>(mesh)));
        _ui.Tick(2);
        var panel = HostOf(entity);

        Assert.True(panel.TryRayToPlane(new Vector3(0.5f, 0.5f, 4), -Vector3.UnitZ, true, out var flat, out var distance));
        Assert.Equal(0.375f * 400, flat.X, 2); // u = 0.25 + 0.5 × 0.25
        Assert.Equal(0.25f * 300, flat.Y, 2);
        Assert.Equal(5, distance, 3);
        Assert.True(panel.TryRayToPlane(new Vector3(1.5f, 0, 4), -Vector3.UnitZ, true, out var bent, out var bentDistance));
        Assert.Equal(0.75f * 400, bent.X, 2);  // halfway along the bent half
        Assert.Equal(150, bent.Y, 2);
        Assert.Equal(5.5f, bentDistance, 3);

        Assert.False(panel.TryRayToPlane(new Vector3(3, 0, 4), -Vector3.UnitZ, true, out _, out _));  // beside it
        Assert.False(panel.TryRayToPlane(new Vector3(0, 0, -6), Vector3.UnitZ, true, out _, out _));  // from behind
    }

    [Fact]
    public void AnUnshadedPanelShinesAsBrightAsItSays()
    {
        var panel = Panel(panel: Settings with { Brightness = 2f });
        Assert.False(Settings.IgnoreExposure); // off by default (ADR 0257)
        _ui.Tick(2);
        Assert.Equal(2f, HostOf(panel).EmissionEnergy);
        World.Get<UiPanel>(panel).IgnoreExposure = true; // no renderer here: exposure 1
        _ui.Tick();
        Assert.Equal(2f, HostOf(panel).EmissionEnergy);
        World.Get<UiPanel>(panel).Shaded = true;
        _ui.Tick();
        Assert.Equal(0f, HostOf(panel).EmissionEnergy);
    }

    [Fact]
    public void AClickOnAPanelIsAnActionAndGivesItTheKeys()
    {
        var panel = Panel();
        _ui.Tick(2);
        var actions = World.ReadEvents<UiAction>();
        Click(Screen(50, 15));
        _ui.Tick();
        Assert.Equal((panel, panel), (World.UiPages.PointedAt, World.UiPages.Focused));
        Assert.Equal(new UiAction(panel, "open", "gate"), Assert.Single(actions.Read().ToArray()));
        Assert.Empty(_ui.Game.Seen.OfType<InputEventMouseButton>()); // the press was on the panel

        // A click off the panel goes to the game and releases the focus.
        Click(new Vector2(5, 5));
        _ui.Tick();
        Assert.Equal((Entity.Null, Entity.Null), (World.UiPages.PointedAt, World.UiPages.Focused));
        Assert.Equal(2, _ui.Game.Seen.OfType<InputEventMouseButton>().Count());

        Click(Screen(50, 15));
        World.Despawn(panel);
        _ui.Tick(2);
        Assert.Equal((Entity.Null, Entity.Null), (World.UiPages.PointedAt, World.UiPages.Focused));
        Assert.Empty(_ui.Server.Screens);
    }

    [Fact]
    public void PagesOverTheGameTakeThePointerBeforePanels()
    {
        var panel = Panel();
        var target = Screen(50, 15);
        var hud = World.Spawn(new UiPage(_ui.Write("UI/hud.rml", UiTestTree.Page("<button action=\"hud\">Hud</button>",
            $"style=\"position: absolute; left: {target.X - 50}px; top: {target.Y - 15}px; width: 120px; height: 40px;\"")))
        { ScaleMode = UiScaleMode.Pixels });
        _ui.Tick(3);
        var actions = World.ReadEvents<UiAction>();
        Click(target);
        Assert.Equal(hud, Assert.Single(actions.Read().ToArray()).Page);
        Assert.True(PointedAt.IsNull);

        World.Get<UiPage>(hud).Visible = false;
        _ui.Tick();
        Click(target);
        Assert.Equal(panel, Assert.Single(actions.Read().ToArray()).Page);
    }

    [Fact]
    public void AFocusedPanelTakesTextAndEscapeReleasesIt()
    {
        var panel = Panel();
        _ui.Tick(2);
        Click(Screen(100, 40)); // the text field below the button
        Assert.Equal(panel, Focused);
        Assert.True(_ui.Server.TextInputActive);

        Assert.True(_ui.Text('h'));
        Assert.True(_ui.Text('i'));
        Assert.True(_ui.Key(Key.A, true)); // a focused text field takes every key
        _ui.Key(Key.A, false);
        _ui.Tick();
        Assert.Equal("hi", Element(panel, "field").Element.GetAttribute("value"));

        // Escape blurs the field first (RmlUi), the next one releases the panel.
        _ui.Key(Key.Escape, true);
        _ui.Key(Key.Escape, false);
        if (!Focused.IsNull)
        {
            World.UiPages.ViewOf(panel)!.Document.AsElement().Focus();
            _ui.Key(Key.Escape, true);
            _ui.Key(Key.Escape, false);
        }

        Assert.True(Focused.IsNull);
        Assert.False(_ui.Key(Key.B, true)); // the game gets keys again
    }

    [Fact]
    public void TheClickActionClicksInTheMiddleOfTheScreen()
    {
        _ui.Tree.Input.Map.Bind("use", "key:E");
        var panel = Panel(new Vector3(1.5f, -1.35f, 0), Settings with { InputMode = PanelInputMode.Crosshair, ClickAction = "use" }); // the button is there
        var actions = World.ReadEvents<UiAction>();
        _ui.Tick(3);
        Assert.Equal(panel, World.UiPages.PointedAt);

        Assert.True(_ui.Key(Key.E, true));
        Assert.True(_ui.Key(Key.E, false));
        Assert.Equal(panel, Assert.Single(actions.Read().ToArray()).Page);

        _ui.Move(500, 200); // the mouse does not move this pointer
        Assert.Equal(50, HostOf(panel).PointerPosition.X, 1);
        Assert.Equal(15, HostOf(panel).PointerPosition.Y, 1);
    }

    [Fact]
    public void AHeldPointerStaysOnThePanelPastItsEdge()
    {
        var panel = Panel();
        _ui.Tick(2);
        var actions = World.ReadEvents<UiAction>();
        var (on, off) = (Screen(50, 15), Screen(-30, 15));
        _ui.Move(on.X, on.Y);
        _ui.Button(MouseButton.Left, true, on.X, on.Y);
        _ui.Move(off.X, off.Y); // still on its plane
        Assert.Equal(panel, PointedAt);
        Assert.Equal(-30, HostOf(panel).PointerPosition.X, 2f); // a pixel of the screen is two of the panel's
        _ui.Move(on.X, on.Y);
        _ui.Button(MouseButton.Left, false, on.X, on.Y);
        Assert.Single(actions.Read().ToArray());
        _ui.Move(off.X, off.Y); // let go: off the panel
        Assert.True(PointedAt.IsNull);
    }

    [Fact]
    public void ABodyInBetweenKeepsThePointerOffButNotThePanelsOwn()
    {
        var terminal = World.Spawn(new LocalTransform(new Vector3(0, 0, -0.2f)), default(GlobalTransform), new Body3D(BodyMode.Static),
            new Collider3D(new BoxShape3D { Size = new Vector3(4, 3, 0.4f) }));
        var panel = Panel(new Vector3(0, 0, 0.2f));
        World.Add(panel, new Parent(terminal));
        _ui.Tick(3);
        _ui.Move(400, 300);
        Assert.Equal(panel, PointedAt);

        World.Spawn(new LocalTransform(new Vector3(0, 0, 5)), new Body3D(BodyMode.Static), new Collider3D(new BoxShape3D { Size = new Vector3(2, 2, 0.2f) }));
        _ui.Tick(3); // physics picks the wall up
        _ui.Move(400, 300);
        Assert.True(PointedAt.IsNull);

        World.Get<UiPanel>(panel).RequireLineOfSight = false;
        _ui.Tick();
        _ui.Move(400, 300);
        Assert.Equal(panel, PointedAt);

        World.Get<UiPanel>(panel).MaxInteractDistance = 5; // it is 10 m away
        _ui.Tick();
        _ui.Move(401, 300);
        Assert.True(PointedAt.IsNull);
    }

    [Fact]
    public void PanelsAreDrawnWhileTheyAreNearAndInView()
    {
        var always = Panel();
        var once = Panel(new Vector3(1, 0, 0), Settings with { UpdateMode = SubViewportUpdateMode.Once });
        var disabled = Panel(new Vector3(-1, 0, 0), Settings with { UpdateMode = SubViewportUpdateMode.Disabled });
        var far = Panel(new Vector3(0, 0, -40));     // 50 m: beyond 30 m
        var behind = Panel(new Vector3(0, 0, 20));   // out of view
        Entity[] all = [always, once, disabled, far, behind];
        _ui.Tick(); // every panel draws once after its document loads
        Assert.All(all, p => Assert.Equal(1, RendersOf(p)));

        _ui.Tick(3);
        Assert.Equal([4, 1, 1, 1, 1], all.Select(RendersOf));
        Assert.Equal(SubViewportUpdateMode.Disabled, World.Read<UiPanel>(once).UpdateMode);

        World.Get<UiPanel>(far).MaxUpdateDistance = 0; // no limit
        World.Get<UiPanel>(once).UpdateMode = SubViewportUpdateMode.Once;
        _ui.Tick(2);
        Assert.Equal([6, 2, 1, 3, 1], all.Select(RendersOf));
        World.Get<MeshInstance>(always).Visible = false;
        _ui.Tick();
        Assert.Equal(6, RendersOf(always));
    }

    [Fact]
    public void AtMostEightPanelsAreDrawnInAFrameTheNearestFirst()
    {
        var panels = Enumerable.Range(0, 10).Select(i => Panel(new Vector3(0, 0, -i * 2))).ToArray();
        _ui.Tick();
        Assert.Equal(UiServer.MaxPanelRendersPerFrame, _ui.Server.PanelsRenderedLastFrame);
        Assert.Equal([1, 1, 1, 1, 1, 1, 1, 1, 0, 0], panels.Select(RendersOf));
        _ui.Tick();
        Assert.Equal([1, 1], panels[8..].Select(RendersOf)); // their first one is still owed
    }

    [Fact]
    public void SteadyFramesWithAPanelThatChangesAllocateNothing()
    {
        var panel = Panel();
        World.UiPages[panel].Set("n", 0);
        _ui.Tick(5);
        _ui.Move(400, 300);
        var n = 0;
        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            World.UiPages[panel].Set("n", n++);
            _ui.Tick();
        }));
        Assert.True(RendersOf(panel) > 5);
    }
}

using System.Numerics;
using MainframeEngine.Ecs;
using Silk.NET.Input;

namespace MainframeEngine.Tests.UI;

/// <summary>Pages of entities on panels in the world (docs/ui/ui-of-entities.md#panels). The pointer and the drawing are <see cref="UiPanel3DTests"/>' matter: it is the same code.</summary>
[Collection(nameof(SerialRmlUi))]
public sealed class EntityPanelTests : IDisposable
{
    private readonly UiTestTree _ui = new(viewport: new Vector2(800, 600));
    private readonly StringName _source;

    public EntityPanelTests()
    {
        _ui.Tree.Root.SetSize(new Vector2(800, 600));
        World.Spawn(At(10), new CameraView { Fov = 60f });
        _source = _ui.Write("UI/terminal.rml", UiTestTree.Page("<button id=\"btn\" action=\"open\" value=\"gate\">{{ label }}</button>", "data-model=\"page\""));
    }

    private World World => _ui.Tree.World;

    public void Dispose() => _ui.Dispose();

    private static LocalTransform At(float z) => new(new Vector3(0, 0, z));

    // 400 by 300 pixels on 4 by 3 m, facing the camera 10 m away.
    private Entity Panel(UiPanel? panel = null)
    {
        var entity = World.Spawn(At(0), new UiPage(_source), panel ?? new UiPanel(new Vector2I(400, 300)) { PixelSize = 0.01f, MaxInteractDistance = 20f });
        World.UiPages[entity].Set("label", "Go");
        return entity;
    }

    private PanelHost HostOf(Entity entity) => (PanelHost)World.UiPages.ViewOf(entity)!.Host!;

    [Fact]
    public void APageOnAPanelIsShownByAMeshOfItsEntity()
    {
        var panel = Panel();
        _ui.Tick(2);
        Assert.Equal("Go", World.UiPages.ViewOf(panel)!.GetElementById("btn")!.InnerRml);
        Assert.Empty(_ui.Server.Screens);
        Assert.True(HostOf(panel).Target.Renders > 0);
        var mesh = World.Read<MeshInstance>(panel);
        Assert.Equal(new Vector2(4, 3), Assert.IsType<QuadMesh>(mesh.Mesh.Value).Size);
        Assert.NotNull(Assert.IsType<StandardMaterial3D>(mesh.Material.Value).EmissionTexture);

        World.Remove<UiPanel>(panel); // over the game from now on
        _ui.Tick(2);
        Assert.False(World.Has<MeshInstance>(panel));
        Assert.Single(_ui.Server.Screens);
        Assert.Equal("Go", World.UiPages.ViewOf(panel)!.GetElementById("btn")!.InnerRml);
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
    public void AClickOnAPanelIsAnActionAndGivesItTheKeys()
    {
        var panel = Panel();
        _ui.Tick(2);
        var actions = World.ReadEvents<UiAction>();
        var at = new Vector2(322, 230); // the button, in the top left corner: 52 pixels to a metre
        _ui.Move(at.X, at.Y);
        _ui.Button(MouseButton.Left, true, at.X, at.Y);
        _ui.Button(MouseButton.Left, false, at.X, at.Y);
        _ui.Tick(2);
        Assert.Equal((panel, panel), (World.UiPages.PointedAt, World.UiPages.Focused));
        Assert.Equal(new UiAction(panel, "open", "gate"), Assert.Single(actions.Read().ToArray()));
        World.Despawn(panel);
        _ui.Tick(2);
        Assert.Equal((Entity.Null, Entity.Null), (World.UiPages.PointedAt, World.UiPages.Focused));
        Assert.Empty(_ui.Server.Screens);
    }

    [Fact]
    public void APanelThatIsDrawnOnceSaysSo()
    {
        var panel = Panel(new UiPanel { UpdateMode = SubViewportUpdateMode.Once, InputMode = PanelInputMode.None });
        _ui.Tick(4);
        var drawn = HostOf(panel).Target.Renders;
        Assert.Equal(SubViewportUpdateMode.Disabled, World.Read<UiPanel>(panel).UpdateMode);
        _ui.Tick(3);
        Assert.Equal(drawn, HostOf(panel).Target.Renders);
        World.Get<UiPanel>(panel).UpdateMode = SubViewportUpdateMode.Once;
        _ui.Tick(3);
        Assert.Equal(drawn + 1, HostOf(panel).Target.Renders);
    }
}

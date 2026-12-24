using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;
using Silk.NET.Input;

namespace Demo.Tests;

/// <summary>A scene of entities, from its file, with the systems of the Demo and a UI. Tests of it are in the collection <see cref="SerialRmlUi"/>.</summary>
public abstract class SceneTest : IDisposable
{
    private uint _frame;

    protected SceneTest(string scene, Action<ServerRegistry>? servers = null)
    {
        Servers.Register(new UiServer(options: new UiServerOptions { HotReload = false, HeadlessViewport = new Vector2(1280, 720) }));
        servers?.Invoke(Servers);
        Tree = new SceneTree(Servers);
        if (Servers.Get<AudioServer>() is { } audio)
            audio.Tree = Tree;
        Tree.Input.Map = ProjectSettings.Load(Path.Combine(AppContext.BaseDirectory, "project.mfproj")).Input;
        Tree.Root.SetSize(new Vector2(1280, 720));
        DemoSystems.AddTo(Tree);
        Tree.Show(DemoScenes.ById(scene)!);
        Tick(3); // a page opens after a frame or two
    }

    protected ServerRegistry Servers { get; } = new();

    protected SceneTree Tree { get; }

    protected World World => Tree.World;

    /// <summary>An entity of the scene.</summary>
    protected Entity this[string id] => World.Resource<SceneEntities>()[id];

    /// <summary>What the controls of the scene say. Setting one is what the player does.</summary>
    protected UiValues Panel => World.Resource<UiPages>()[this["panel"]];

    protected UiView PanelView => World.Resource<UiPages>().ViewOf(this["panel"])!;

    public virtual void Dispose()
    {
        Tree.Shutdown();
        Servers.Dispose();
        GC.SuppressFinalize(this);
    }

    protected void Tick(int frames = 1)
    {
        for (var i = 0; i < frames; i++)
            TestTime.Tick(Tree, ref _frame);
    }

    /// <summary>Presses the button of the panel with this action.</summary>
    protected void Press(string action)
    {
        PanelView.QuerySelector($"[action={action}]")!.PerformClick();
        Tick(2);
    }

    /// <summary>Clicks a place in the window, where the scene is.</summary>
    protected void Click(Vector2 place)
    {
        foreach (var pressed in (ReadOnlySpan<bool>)[true, false])
            Tree.PushInput(new InputEventMouseButton { Button = MouseButton.Left, Pressed = pressed, Position = place });
        Tick(2);
    }

    /// <summary>A component of an entity of the scene.</summary>
    protected ref readonly T Read<T>(string id) where T : unmanaged => ref World.Read<T>(this[id]);

    /// <summary>The shape an entity shows.</summary>
    protected DemoShape Shape(string id) => (DemoShape)Read<Drawing>(id).Picture.Value!;
}

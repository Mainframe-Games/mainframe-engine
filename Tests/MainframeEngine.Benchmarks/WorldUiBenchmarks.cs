using System.Numerics;
using BenchmarkDotNet.Attributes;
using MainframeEngine.Ecs;

namespace MainframeEngine.Benchmarks;

/// <summary>
/// G11 world-space UI costs on the CPU: one frame of 100 markers (projection, fade, edge clamp, sort, then RmlUi updating
/// the page's 100 data-bound rows, budget 0.3 ms), and laying out the glyphs of a two-line
/// label in the world after its text changed. No GPU.
/// </summary>
[MemoryDiagnoser]
public class WorldUiBenchmarks : IDisposable
{
    private ServerRegistry _servers = null!;
    private SceneTree _tree = null!;
    private Entity _camera;
    private readonly LabelRun _label = new();
    private readonly LabelLayout _layout = new LabelStyle { FontSize = 32 }.Layout;
    private uint _frame;
    private int _text;

    [GlobalSetup]
    public void Setup()
    {
        _servers = new ServerRegistry();
        _servers.Register(new UiServer(options: new UiServerOptions { HotReload = false, HeadlessViewport = new Vector2(1280, 720) }));
        _tree = new SceneTree(_servers);
        _tree.Root.SetSize(new Vector2(1280, 720));
        var world = _tree.World;
        _camera = world.Spawn(new LocalTransform(new Vector3(0, 2, 20), Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.Atan(0.1f)), Vector3.One), new CameraView());
        world.Spawn(new UiPage(MarkerBoard.DefaultSource) { AutoFocus = false, ScaleMode = UiScaleMode.Pixels }, new MarkerBoard());
        var npc = ResourceHandle.Of(new MarkerStyle { ScaleWithDistance = true, Offscreen = MarkerOffscreen.ClampToEdge });
        var waypoint = ResourceHandle.Of(new MarkerStyle { Kind = "waypoint", ScaleWithDistance = true, Offscreen = MarkerOffscreen.ClampToEdge });
        for (var i = 0; i < 100; i++)
            world.Spawn(new LocalTransform(new Vector3(i % 10 * 3 - 15, 0, i / 10 * -3)), new UiMarker($"Npc {i}", i % 10 == 0 ? waypoint : npc) { Value = i / 100f });

        for (var i = 0; i < 10; i++)
            Markers100Frame();
        LabelRebuild();
    }

    /// <summary>One tree tick with the camera moving: every marker moves on screen and its row is re-read by RmlUi.</summary>
    [Benchmark]
    public void Markers100Frame()
    {
        _tree.World.Get<LocalTransform>(_camera).Translation.X += 0.001f;
        _tree.Tick(new GameTime { DeltaTime = 1f / 60f, FrameCount = ++_frame });
    }

    /// <summary>A two-line label whose text changed: line breaking and glyph quads (glyphs cached).</summary>
    [Benchmark]
    public int LabelRebuild()
    {
        _label.Update((++_text & 1) == 0 ? "Gate\nopen" : "Gate\nshut", _layout);
        return _label.Glyphs.Length;
    }

    [GlobalCleanup]
    public void Dispose()
    {
        _tree?.Shutdown();
        _servers?.Dispose();
        GC.SuppressFinalize(this);
    }
}

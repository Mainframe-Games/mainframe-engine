using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.RenderTests.Host.Scenes;

using MainframeEngine.Upgrade;
using Color = System.Drawing.Color;

/// <summary>
/// Object-ID picking and an offscreen view. Frame 3 requests picks at the projected centres of three boxes and at a
/// sky pixel of the main view, and at the centre of an <see cref="OffscreenView"/> (its own world: a sphere under its
/// own camera and light) shown in the corner through a UI image (<c>engine://picking-preview</c>), and a region of a third
/// view (G7.4 box selection: a box in it, one hidden behind that box, one outside). Frame 15 checks every result.
/// </summary>
public sealed class PickingScene(HostOptions host) : MeshSceneBase(host)
{
    private const uint PickFrame = 3, CheckFrame = 15;

    private readonly List<(string What, Task<PickResult> Task, Entity Expected)> _picks = [];
    private readonly MeshInstance3D[] _boxes = new MeshInstance3D[3];
    private OffscreenView _view = null!;
    private OffscreenView _frozen = null!;
    private MeshInstance3D _sphere = null!;
    private MeshInstance3D _frozenBox = null!;
    private PickHandle _polled;
    private OffscreenView _region = null!;
    private readonly MeshInstance3D[] _regionBoxes = new MeshInstance3D[3];
    private Task<PickResult[]>? _regionPick;
    private ShownScene _viewScene = null!, _frozenScene = null!, _regionScene = null!;
    private bool _checked;
    private bool _registered;

    protected override void Build(Node3D scene)
    {
        Color[] colors = [Color.FromArgb(255, 220, 80, 80), Color.FromArgb(255, 80, 200, 80), Color.FromArgb(255, 80, 120, 220)];
        for (var i = 0; i < 3; i++)
        {
            _boxes[i] = new MeshInstance3D
            {
                Name = $"Box{i}",
                Position = new Vector3((i - 1) * 2f, 0.5f, 0),
                Mesh = new BoxMesh(),
                MaterialOverride = new StandardMaterial3D { ShadingMode = ShadingMode.BlinnPhong, AlbedoColor = colors[i] },
            };
            scene.AddChild(_boxes[i]);
        }

        // Offscreen view of another world: rendered before the main pass, shown by a UI image.
        _view = new OffscreenView(96, 96) { ClearColor = new(30 / 255f, 30 / 255f, 40 / 255f) };
        var preview = new Node3D { Name = "Preview" };
        var camera = new Camera3D { Name = "PreviewCamera", Position = new Vector3(0, 0.5f, 3f) };
        camera.LookAt(Vector3.Zero);
        preview.AddChild(camera);
        var light = new DirectionalLight3D { Name = "PreviewLight" };
        light.LookAt(Vector3.Normalize(new Vector3(-1, -1, -1)));
        preview.AddChild(light);
        _sphere = new MeshInstance3D
        {
            Name = "PreviewSphere",
            Mesh = new SphereMesh(),
            MaterialOverride = new StandardMaterial3D { ShadingMode = ShadingMode.BlinnPhong, AlbedoColor = Color.FromArgb(255, 240, 200, 80) },
        };
        preview.AddChild(_sphere);
        _viewScene = Show(preview, _view);

        // Rendered once, then frozen: picks must still be answered (an ID-only pass).
        _frozen = new OffscreenView(32, 32) { UpdateMode = SubViewportUpdateMode.Once };
        var frozen = new Node3D { Name = "Frozen" };
        var frozenCamera = new Camera3D { Name = "FrozenCamera", Position = new Vector3(0, 0, 3f) };
        frozen.AddChild(frozenCamera);
        _frozenBox = new MeshInstance3D { Name = "FrozenBox", Mesh = new BoxMesh() };
        frozen.AddChild(_frozenBox);
        _frozenScene = Show(frozen, _frozen);

        // A region pick (editor box selection, G7.4): a box in the rectangle, one hidden behind it, one outside it.
        _region = new OffscreenView(64, 32);
        var region = new Node3D { Name = "Region" };
        region.AddChild(new Camera3D { Name = "RegionCamera", Position = new Vector3(0, 0, 5f) });
        string[] names = ["InBox", "Occluded", "Outside"];
        Vector3[] positions = [new(-1.2f, 0, 0), new(-1.92f, 0, -3f), new(1.6f, 0, 0)]; // the second on the camera ray through the first
        for (var i = 0; i < 3; i++)
        {
            _regionBoxes[i] = new MeshInstance3D { Name = names[i], Position = positions[i], Mesh = new BoxMesh() };
            region.AddChild(_regionBoxes[i]);
        }

        _regionScene = Show(region, _region);
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
        var render = Servers.Render!;
        if (!_registered && _view.Viewport.ColorTarget is not null)
        {
            // The target exists once the view has rendered. engine:// textures must be registered before a document loads
            // them, so the preview document is added only now.
            Servers.Get<UiServer>()!.RegisterTexture("picking-preview", _view);
            _registered = true;
            ShowDocument("""<rml><head><style>body{pointer-events:none;} img{position:absolute;left:8dp;top:8dp;width:96dp;height:96dp;}</style></head><body><img src="engine://picking-preview"/></body></rml>""");
        }

        if (gameTime.FrameCount == PickFrame)
        {
            foreach (var box in _boxes)
                if (Project(box.GlobalPosition) is { } pixel)
                    _picks.Add((box.Name, render.PickAsync((int)pixel.X, (int)pixel.Y), Shown[box]));
            _picks.Add(("sky", render.PickAsync((int)Vulkan.SwapchainExtent.Width / 2, 2), default));
            _picks.Add(("outside", render.PickAsync(-5, 10), default));
            _picks.Add(("preview", _view.PickAsync(_view.Width / 2, _view.Height / 2), _viewScene[_sphere]));
            _picks.Add(("preview corner", _view.PickAsync(2, 2), default));
            _picks.Add(("frozen view", _frozen.PickAsync(16, 16), _frozenScene[_frozenBox]));
            _polled = render.RequestPick((int)Project(_boxes[0].GlobalPosition)!.Value.X, (int)Project(_boxes[0].GlobalPosition)!.Value.Y);
            _regionPick = _region.PickRegionAsync(0, 0, _region.Width / 2, _region.Height);
        }

        if (gameTime.FrameCount == CheckFrame)
        {
            _checked = true;
            if (_regionPick is not { IsCompletedSuccessfully: true, Result: var found })
                Fail("the region pick did not complete");
            else if (found.Length != 1 || found[0].Entity != _regionScene[_regionBoxes[0]])
                Fail($"region pick: expected InBox only, got [{string.Join(", ", found)}]");
            foreach (var (what, task, expected) in _picks)
            {
                if (!task.IsCompletedSuccessfully)
                {
                    Fail($"pick '{what}' did not complete within {CheckFrame - PickFrame} frames ({task.Status})");
                    continue;
                }

                var result = task.Result;
                if (result.Entity != expected || result.Hit != !expected.IsNull)
                    Fail($"pick '{what}': expected {expected}, got {result.Entity} (id {result.ObjectId})");
            }

            if (!render.TryGetPickResult(_polled, out var polled) || polled.Entity != Shown[_boxes[0]])
                Fail($"polled pick: expected {_boxes[0].Name}, got {polled.Entity}");
            if (render.TryGetPickResult(_polled, out _))
                Fail("a polled result was returned twice");
            if (_view.RenderCount == 0 || _view.Viewport.ColorImage is null || !_registered)
                Fail("the sub-viewport was not rendered or registered as a UI texture");
            if (_frozen.RenderCount != 1 || _frozen.UpdateMode != SubViewportUpdateMode.Disabled)
                Fail($"the UpdateMode.Once view rendered {_frozen.RenderCount} times");
        }
    }

    protected override void DisposeScene()
    {
        if (!_checked)
            Fail($"the picking self-check did not run (frame {CheckFrame})");
    }
}


/// <summary>
/// <see cref="OffscreenView.Capture"/> and a transparent 3D background (ADR 0136): a view of 128x128 with a transparent background renders
/// a lit sphere into its own world; frame 5 asks for its image, which must arrive with a transparent corner and an
/// opaque, lit centre. The capture is saved next to the frames (subviewport-capture.png) for inspection.
/// </summary>
public sealed class SubViewportCaptureScene(HostOptions host) : MeshSceneBase(host)
{
    private OffscreenView _view = null!;
    private int _frames;
    private bool _captured;

    protected override void Build(Node3D scene)
    {
        _view = new OffscreenView(128, 128) { TransparentBackground = true };
        var icon = new Node3D { Name = "Icon" };
        var camera = new Camera3D { Name = "IconCamera", Position = new Vector3(0, 0, 3), Fov = 30f, Current = true };
        icon.AddChild(camera);
        var sun = new DirectionalLight3D { Name = "IconSun", Energy = 1.2f };
        sun.LookAt(Vector3.Normalize(new Vector3(-0.4f, -1f, -0.6f)));
        icon.AddChild(sun);
        icon.AddChild(new MeshInstance3D
        {
            Name = "Ball",
            Mesh = new SphereMesh { Radius = 0.5f, Height = 1f },
            MaterialOverride = new StandardMaterial3D { ShadingMode = ShadingMode.BlinnPhong, AlbedoColor = Color.FromArgb(255, 220, 60, 60) },
        });
        Show(icon, _view);
    }

    protected override void OnFrame(in GameTime gameTime)
    {
        _frames++;
        if (_frames == 5)
            _view.Capture(OnCaptured);
        if (_frames == 19 && !_captured)
            Fail("OffscreenView.Capture delivered nothing within 14 frames.");
    }

    private void OnCaptured(FrameCapture capture)
    {
        _captured = true;
        capture.SavePng(Path.Combine(Host.OutputDirectory, "subviewport-capture.png"));
        if (capture.Width != 128 || capture.Height != 128)
            Fail($"capture is {capture.Width}x{capture.Height}, expected 128x128");
        var corner = capture.Pixels.AsSpan(0, 4).ToArray();
        var centre = capture.Pixels.AsSpan((64 * 128 + 64) * 4, 4).ToArray();
        if (corner[3] != 0)
            Fail($"corner alpha {corner[3]}, expected 0 (TransparentBackground)");
        if (centre[3] != 255)
            Fail($"centre alpha {centre[3]}, expected 255");
        if (centre[0] < 80 || centre[0] <= centre[2])
            Fail($"centre ({centre[0]}, {centre[1]}, {centre[2]}) is not the lit red ball");
    }
}

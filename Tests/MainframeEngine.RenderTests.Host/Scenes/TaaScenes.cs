using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.RenderTests.Host.Scenes;

using MainframeEngine.Upgrade;

using Color = System.Drawing.Color;

/// <summary>
/// TAA's edges (ADR 0166): thin unshaded white bars at shallow angles (long staircases without anti-aliasing) and a fan
/// of sub-pixel-wide spokes (they break up into dashes without it) over the dark clear colour, a still camera. Run with
/// <c>--aa none</c>, <c>--aa taa</c>, or at a higher <c>--scale</c> without anti-aliasing as the supersampled reference
/// the test box-filters down: TAA's converged frame must be much closer to it than the aliased one. ADR 0174: as
/// <c>taau</c> (TAAU at a render scale of 0.75) and <c>fsr1</c> (FSR 1 at 0.75, TAA off) it checks at every capture that
/// the main view renders at the scaled size and that the expected upscale ran.
/// </summary>
public sealed class TaaEdgesScene(HostOptions host) : RenderTestGame(host)
{
    /// <summary>
    /// The camera drifts sideways by this many metres a frame (taa-edges-drift: about a third of a pixel at 320 × 240, the
    /// Demo's orbit): TAA's resolve must stay about as sharp as under a still camera.
    /// </summary>
    public float Drift { get; init; }

    private Camera3D _camera = null!;

    protected override void OnFrameCaptured(FrameCapture capture)
    {
        base.OnFrameCaptured(capture);
        if (Host.RenderScale is not { } scale || Servers.Render?.PostEffects is not { } effects)
            return;
        var expected = RenderScaling.RenderExtent(Vulkan.SwapchainExtent, scale);
        var render = Vulkan.RenderExtent;
        if (render.Width != expected.Width || render.Height != expected.Height)
            Fail($"The main view renders at {render.Width}x{render.Height}, expected {expected.Width}x{expected.Height}.");
        if (capture.Width != Vulkan.SwapchainExtent.Width)
            Fail($"The capture is {capture.Width} wide, the window {Vulkan.SwapchainExtent.Width}.");
        var taa = effects.Find<TaaEffect>()!;
        var upscale = effects.Find<SpatialUpscaleEffect>()!;
        if (Host.Scaling == Scaling3DMode.Taau && (taa.AccumulatedFrames == 0 || upscale.UpscaledFrames > 1))
            Fail($"TAAU: {taa.AccumulatedFrames} resolved frames, {upscale.UpscaledFrames} spatial upscales (at most the first frame).");
        if (Host.Scaling == Scaling3DMode.Fsr && (upscale.EasuFrames == 0 || taa.IsCreated))
            Fail($"FSR 1: {upscale.EasuFrames} EASU frames, TAA {(taa.IsCreated ? "created" : "off")}.");
        if (Host.Scaling == Scaling3DMode.Dlss)
            CheckUpscaler(effects.Find<UpscalerEffect>()!, taa, upscale);
    }

    // DLSS's place in the frame: the upscaler that started writes every frame but the first (no motion vectors yet), any other is TAAU.
    private void CheckUpscaler(UpscalerEffect effect, TaaEffect taa, SpatialUpscaleEffect upscale)
    {
        var starts = Host.Upscaler is TestUpscalerKind.Works or TestUpscalerKind.WrongJitter or TestUpscalerKind.WrongMotion or TestUpscalerKind.Declines or TestUpscalerKind.Dlss;
        var mode = Vulkan.ActiveScaling3DMode;
        if (mode != (starts ? Scaling3DMode.Dlss : Scaling3DMode.Taau))
            Fail($"{Host.Upscaler?.ToString() ?? "No upscaler"}: the active mode is {mode}.");
        if (starts == taa.IsCreated)
            Fail($"{mode}: TAA was {(taa.IsCreated ? "created" : "not created")}.");
        if (Host.Upscaler == TestUpscalerKind.Declines ? effect.Frames != 0 || upscale.UpscaledFrames == 0 : starts && (effect.Frames == 0 || upscale.UpscaledFrames > 1))
            Fail($"{Host.Upscaler}: {effect.Frames} frames upscaled, {upscale.UpscaledFrames} spatially.");
    }

    protected override void LoadScene()
    {
        var scene = new Node3D { Name = nameof(TaaEdgesScene) };
        _camera = new Camera3D { Name = "Camera", Position = new Vector3(0f, 0f, 3f) };
        scene.AddChild(_camera);
        var white = new StandardMaterial3D { AlbedoColor = Color.White, ShadingMode = ShadingMode.Unshaded };

        // Bars: 3 cm thick, tilted 1.5° to 14° (left half of the view).
        float[] angles = [1.5f, 3.5f, 6f, 9f, 14f];
        for (var i = 0; i < angles.Length; i++)
        {
            scene.AddChild(new MeshInstance3D
            {
                Name = $"Bar{i}",
                Position = new Vector3(-0.9f, -1.0f + i * 0.5f, 0f),
                RotationDegrees = new Vector3(0f, 0f, angles[i]),
                Mesh = new BoxMesh { Size = new Vector3(2.2f, 0.03f, 0.05f) },
                MaterialOverride = white,
            });
        }

        // Spokes: 7 mm wide (under a pixel), fanning out from a hub on the right.
        for (var i = 0; i < 14; i++)
        {
            var angle = 8f + i * 12f;
            var direction = new Vector2(MathF.Cos(float.DegreesToRadians(angle)), MathF.Sin(float.DegreesToRadians(angle)));
            scene.AddChild(new MeshInstance3D
            {
                Name = $"Spoke{i}",
                Position = new Vector3(1.35f + direction.X * 0.65f, -0.2f + direction.Y * 0.65f, 0f),
                RotationDegrees = new Vector3(0f, 0f, angle),
                Mesh = new BoxMesh { Size = new Vector3(1.3f, 0.007f, 0.01f) },
                MaterialOverride = white,
            });
        }

        Show(scene);
    }

    protected override void UpdateScene(in GameTime gameTime) =>
        _camera.Position = new Vector3(Drift * gameTime.FrameCount, 0f, 3f);

    protected override void DisposeScene()
    {
    }
}

/// <summary>
/// TAA flicker (ADR 0166): a floor of thin unshaded strips, cream and navy in turn, seen at a grazing angle under a
/// still camera, so several strips share each pixel row. The jitter then flips whole rows of pixels between the two
/// colours together (the way an edge-on checkered face aliases): every sample of a 3 × 3 neighbourhood can show one
/// colour on one frame and the other on the next. A converged resolve must hold still; the test compares consecutive
/// frames. With <see cref="Glass"/> (taa-flicker-glass, #293) a half-transparent pane, tilted a few degrees, covers the
/// middle of the view: the strips seen through it and the pane's own edges must hold as still.
/// </summary>
public sealed class TaaFlickerScene(HostOptions host) : RenderTestGame(host)
{
    public bool Glass { get; init; }

    protected override void LoadScene()
    {
        var scene = new Node3D { Name = nameof(TaaFlickerScene) };
        var camera = new Camera3D { Name = "Camera", Position = new Vector3(0f, 0.12f, 2f), Fov = 50f };
        scene.AddChild(camera);
        camera.LookAt(new Vector3(0f, 0f, -2f));
        var cream = new StandardMaterial3D { AlbedoColor = Color.FromArgb(230, 200, 120), ShadingMode = ShadingMode.Unshaded };
        var navy = new StandardMaterial3D { AlbedoColor = Color.FromArgb(40, 60, 90), ShadingMode = ShadingMode.Unshaded };
        const float strip = 0.06f; // along the view: a few strips per pixel row at the far end
        for (var i = 0; i < 80; i++)
        {
            scene.AddChild(new MeshInstance3D
            {
                Name = $"Strip{i}",
                Position = new Vector3(0f, 0f, 1f - (i + 0.5f) * strip),
                Mesh = new PlaneMesh { Size = new Vector2(4f, strip) },
                MaterialOverride = i % 2 == 0 ? cream : navy,
            });
        }

        if (Glass)
        {
            scene.AddChild(new MeshInstance3D
            {
                Name = "Glass",
                Position = new Vector3(0f, 0.08f, 1.2f),
                RotationDegrees = new Vector3(0f, 0f, 7f),
                Mesh = new BoxMesh { Size = new Vector3(0.24f, 0.08f, 0.005f) },
                MaterialOverride = new StandardMaterial3D
                {
                    AlbedoColor = Color.FromArgb(90, 180, 220, 255),
                    Transparency = AlphaMode.Blend,
                    ShadingMode = ShadingMode.Unshaded,
                },
            });
        }

        Show(scene);
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
    }

    protected override void DisposeScene()
    {
    }
}

/// <summary>
/// TAA ghosting (ADR 0166), self-checked: a red unshaded box slides right across a flat grey unshaded wall at
/// <see cref="Speed"/> (about 3 pixels a frame at 320 × 240) under a still camera. At every captured frame the box's trail
/// — the band it covered since it started, behind its current trailing edge — must show the wall, not a smear of red, and
/// the box itself must still be red. <c>--count 1</c> adds camera cuts: <see cref="RenderServer.ResetTemporalHistory"/>
/// at <see cref="ResetFrame"/> and a switch to a second camera at the same pose at <see cref="SwitchFrame"/>; with a
/// resize (the test passes <c>--resize</c>), the TAA effect must have started a new history exactly
/// <see cref="ExpectedResets"/> times by the capture.
/// </summary>
public sealed class TaaGhostScene(HostOptions host) : RenderTestGame(host)
{
    public const float Speed = 0.04f; // m per frame
    public const float StartX = -2.4f;
    public const float BoxSize = 0.6f;
    public const uint ResetFrame = 20;
    public const uint SwitchFrame = 30;

    /// <summary>First frame, <see cref="ResetFrame"/>, <see cref="SwitchFrame"/> and the resize.</summary>
    public const long ExpectedResets = 4;

    private static readonly Color Wall = Color.FromArgb(255, 120, 124, 128);
    private static readonly Color Red = Color.FromArgb(255, 230, 40, 30);

    /// <summary>
    /// The box is a half-transparent pane of glass (taa-ghost-glass): it writes no depth or motion vectors, so only the
    /// scene alpha's mark tells TAA where it is, and its trail must be the wall too.
    /// </summary>
    public bool Glass { get; init; }

    private Camera3D _camera = null!;
    private Camera3D _second = null!;
    private MeshInstance3D _box = null!;
    private float _x = StartX;
    private uint _frame;

    protected override void LoadScene()
    {
        var scene = new Node3D { Name = nameof(TaaGhostScene) };
        _camera = new Camera3D { Name = "Camera", Position = new Vector3(0f, 0f, 4f) };
        _second = new Camera3D { Name = "Second", Position = new Vector3(0f, 0f, 4f), Current = false };
        scene.AddChild(_camera);
        scene.AddChild(_second);
        scene.AddChild(new MeshInstance3D
        {
            Name = "Wall",
            Position = new Vector3(0f, 0f, -1f),
            Mesh = new BoxMesh { Size = new Vector3(30f, 30f, 0.1f) },
            MaterialOverride = new StandardMaterial3D { AlbedoColor = Wall, ShadingMode = ShadingMode.Unshaded },
        });
        _box = new MeshInstance3D
        {
            Name = "Box",
            Position = new Vector3(StartX, 0f, 0f),
            Mesh = new BoxMesh { Size = new Vector3(BoxSize) },
            MaterialOverride = Glass
                ? new StandardMaterial3D { AlbedoColor = Color.FromArgb(128, Red), Transparency = AlphaMode.Blend, ShadingMode = ShadingMode.Unshaded }
                : new StandardMaterial3D { AlbedoColor = Red, ShadingMode = ShadingMode.Unshaded },
        };
        scene.AddChild(_box);
        Show(scene);
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
        _frame = gameTime.FrameCount;
        _x = StartX + Speed * _frame;
        _box.Position = new Vector3(_x, 0f, 0f);
        if (Host.Count != 1)
            return;
        if (_frame == ResetFrame)
            Servers.Render!.ResetTemporalHistory();
        if (_frame == SwitchFrame)
            Shown.Get<CameraView>(_second).Priority = 1;
    }

    protected override void OnFrameCaptured(FrameCapture capture)
    {
        base.OnFrameCaptured(capture);
        CheckTrail(capture);
        if (Host is { Count: 1, Upscaler: null } && Servers.Render?.PostEffects?.Find<TaaEffect>() is { } taa && taa.ResetFrames != ExpectedResets)
            Fail($"TAA started {taa.ResetFrames} histories by frame {_frame}, expected {ExpectedResets} (first frame, reset, camera switch, resize).");
        if (Host is { Count: 1, Upscaler: TestUpscalerKind.Works or TestUpscalerKind.Dlss } && Servers.Render!.PostEffects!.Find<UpscalerEffect>()!.ResetFrames is var resets && resets != ExpectedResets)
            Fail($"The upscaler was told to start over {resets} times by frame {_frame}, expected {ExpectedResets}.");
    }

    // The trail band behind the box's trailing edge must be the wall's colour (read far from the box's path).
    private void CheckTrail(FrameCapture capture)
    {
        var (min, max) = ScreenRect(capture, _x);
        var (start, _) = ScreenRect(capture, StartX);
        var margin = 3f * Host.Scale;
        int x0 = Math.Max(0, (int)start.X), x1 = (int)(min.X - margin);
        int y0 = (int)(min.Y + margin), y1 = (int)(max.Y - margin);
        if (x1 - x0 < 10 || y1 <= y0)
        {
            Fail($"Frame {_frame}: the trail is too short to check ({x0}..{x1}).");
            return;
        }

        var reference = Pixel(capture, capture.Width / 2, 4); // wall, above the box's path
        int pixels = 0, off = 0, worst = 0;
        for (var y = y0; y <= y1; y++)
        {
            for (var x = x0; x <= x1; x++)
            {
                var p = Pixel(capture, x, y);
                var delta = Math.Max(Math.Abs(p.R - reference.R), Math.Max(Math.Abs(p.G - reference.G), Math.Abs(p.B - reference.B)));
                worst = Math.Max(worst, delta);
                pixels++;
                if (delta > 3)
                    off++;
            }
        }

        // Glass: lavapipe leaves one faint column (up to 7 of 255) where the pane's edge passed; the trail without the
        // scene alpha's mark is thousands of pixels, 60 off.
        if (worst > 8 || off > pixels / (Glass ? 50 : 200))
            Fail($"Frame {_frame}: the box's trail is not the wall: {off} of {pixels} pixels differ by more than 3, worst {worst}.");

        var centre = Pixel(capture, (int)((min.X + max.X) / 2), (int)((min.Y + max.Y) / 2));
        if (centre.R < centre.G + (Glass ? 60 : 120)) // half red over the grey wall
            Fail($"Frame {_frame}: the box's centre is not red: {centre} (capture {capture.Width}x{capture.Height}, swapchain " +
                 $"{Vulkan.SwapchainExtent.Width}x{Vulkan.SwapchainExtent.Height}, render scale {Vulkan.Scaling3DScale}, rendered frame {RenderedFrameCount}).");
    }

    // The box's pixel rectangle with its centre at x (its 8 corners projected by the main camera).
    private (Vector2 Min, Vector2 Max) ScreenRect(FrameCapture capture, float x)
    {
        var camera = _camera.SyncRenderCamera((float)capture.Width / capture.Height);
        var viewProjection = camera.ViewMatrix * camera.ProjectionMatrix;
        var min = new Vector2(float.MaxValue);
        var max = new Vector2(float.MinValue);
        for (var corner = 0; corner < 8; corner++)
        {
            var offset = new Vector3((corner & 1) == 0 ? -1 : 1, (corner & 2) == 0 ? -1 : 1, (corner & 4) == 0 ? -1 : 1) * (BoxSize / 2f);
            var clip = Vector4.Transform(new Vector4(new Vector3(x, 0f, 0f) + offset, 1f), viewProjection);
            var pixel = new Vector2((clip.X / clip.W * 0.5f + 0.5f) * capture.Width, (0.5f - clip.Y / clip.W * 0.5f) * capture.Height);
            min = Vector2.Min(min, pixel);
            max = Vector2.Max(max, pixel);
        }

        return (min, max);
    }

    private static (int R, int G, int B) Pixel(FrameCapture capture, int x, int y)
    {
        var i = (y * capture.Width + x) * 4;
        return (capture.Pixels[i], capture.Pixels[i + 1], capture.Pixels[i + 2]);
    }

    protected override void DisposeScene()
    {
    }
}

/// <summary>
/// A scene change from glass to a scene without geometry under TAA (taa-glass-scene-change): a half-transparent pane
/// and a batched label over a grey wall, then at <see cref="ChangeFrame"/> a scene holding only a camera. The new scene prepares no mesh
/// draws, so last frame's draws (the freed pane's mesh and material) must not reach TAA's glass depth and velocity pass
/// (the Demo crashed in <c>MeshRenderer.BindMesh</c> leaving Basic 3D).
/// </summary>
public sealed class TaaGlassSceneChangeScene(HostOptions host) : RenderTestGame(host)
{
    public const uint ChangeFrame = 10;

    protected override void LoadScene()
    {
        var scene = new Node3D { Name = nameof(TaaGlassSceneChangeScene) };
        scene.AddChild(new Camera3D { Name = "Camera", Position = new Vector3(0f, 0f, 4f) });
        scene.AddChild(new MeshInstance3D
        {
            Name = "Wall",
            Position = new Vector3(0f, 0f, -1f),
            Mesh = new BoxMesh { Size = new Vector3(30f, 30f, 0.1f) },
            MaterialOverride = new StandardMaterial3D { AlbedoColor = Color.FromArgb(120, 124, 128), ShadingMode = ShadingMode.Unshaded },
        });
        scene.AddChild(new MeshInstance3D
        {
            Name = "Glass",
            Mesh = new BoxMesh { Size = new Vector3(1f, 1f, 0.05f) },
            MaterialOverride = new StandardMaterial3D
            {
                AlbedoColor = Color.FromArgb(90, 180, 220, 255),
                Transparency = AlphaMode.Blend,
                ShadingMode = ShadingMode.Unshaded,
            },
        });
        // A batched label draws its depth and velocity in the same pass: freed with the scene too.
        scene.AddChild(new Label3D { Name = "Label", Position = new Vector3(0f, 1f, 0f), Text = "GLASS", FontSize = 64, PixelSize = 0.004f });
        Show(scene);
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
        if (gameTime.FrameCount != ChangeFrame)
            return;
        var empty = new Node3D { Name = "Empty" };
        empty.AddChild(new Camera3D { Name = "Camera", Position = new Vector3(0f, 0f, 4f) });
        Show(empty);
    }

    protected override void DisposeScene()
    {
    }
}

/// <summary>
/// In-world text under TAA (taa-label): three batched <see cref="Label3D"/>s (a blended billboard, a cutout and a
/// <see cref="Label3D.NoDepthTest"/> one) and a shadow-casting cutout (a mesh on the mesh batcher, which the depth prepass
/// draws) slide <see cref="Speed"/> a frame (about 2 pixels at 320 × 240) in front of a wall
/// of narrow vertical stripes, as a name tag does above a walking character. Without <c>--count 1</c> the camera is still;
/// with it the camera follows the labels, so the stripes move behind them. Labels that write no depth or motion vectors
/// are reprojected by the wall's motion and smear; the test compares each label's pixels with a supersampled run.
/// </summary>
public sealed class TaaLabelScene(HostOptions host) : RenderTestGame(host)
{
    public const float Speed = 0.04f; // m per frame
    public const float StartX = -2f;
    public const float CameraZ = 4f, Fov = 60f;
    public const string Text = "WALKER 42";

    /// <summary>Half the size of the rectangle that holds a label (world units), for the test's pixel regions.</summary>
    public static readonly Vector2 LabelHalfSize = new(0.85f, 0.2f);

    /// <summary>The labels' heights: blended, cutout, no depth test.</summary>
    public static readonly float[] Rows = [1.5f, 0.5f, -0.5f];

    private const float StripeWidth = 0.15f;

    private Camera3D _camera = null!;
    private readonly Label3D[] _labels = new Label3D[3];

    /// <summary>The labels' x at <paramref name="frame"/>.</summary>
    public static float LabelX(uint frame) => StartX + Speed * frame;

    /// <summary>The framebuffer pixel of a point on the labels' plane (z = 0) for a camera at <paramref name="cameraX"/>.</summary>
    public static Vector2 ToPixel(Vector2 point, float cameraX, int width, int height)
    {
        var halfHeight = CameraZ * MathF.Tan(Fov * MathF.PI / 360f);
        var halfWidth = halfHeight * width / height;
        return new Vector2(((point.X - cameraX) / halfWidth + 1f) * 0.5f * width, (1f - point.Y / halfHeight) * 0.5f * height);
    }

    protected override void LoadScene()
    {
        var scene = new Node3D { Name = nameof(TaaLabelScene) };
        _camera = new Camera3D { Name = "Camera", Position = new Vector3(0f, 0f, CameraZ), Fov = Fov };
        scene.AddChild(_camera);
        var stripe = new BoxMesh { Size = new Vector3(StripeWidth, 30f, 0.1f) };
        var dark = new StandardMaterial3D { AlbedoColor = Color.FromArgb(255, 60, 64, 70), ShadingMode = ShadingMode.Unshaded };
        var light = new StandardMaterial3D { AlbedoColor = Color.FromArgb(255, 130, 134, 140), ShadingMode = ShadingMode.Unshaded };
        for (var i = -60; i <= 60; i++)
            scene.AddChild(new MeshInstance3D
            {
                Name = $"Stripe{i + 60}",
                Position = new Vector3(i * StripeWidth, 0f, -1f),
                Mesh = stripe,
                MaterialOverride = (i & 1) == 0 ? dark : light,
            });
        for (var row = 0; row < _labels.Length; row++)
        {
            _labels[row] = new Label3D
            {
                Name = row switch { 0 => "Blended", 1 => "Cutout", _ => "NoDepthTest" },
                Position = new Vector3(StartX, Rows[row], 0f),
                Text = Text,
                FontSize = 64,
                PixelSize = 0.004f,
                Billboard = row == 0 ? BillboardMode.Enabled : BillboardMode.Disabled,
                AlphaCut = row == 1 ? SpriteAlphaCut.Discard : SpriteAlphaCut.Disabled,
                CastShadows = false,
                OutlineSize = row == 1 ? 0 : 12, // a cutout's outline hides its text (both are opaque at one depth)
                NoDepthTest = row == 2,
            };
            scene.AddChild(_labels[row]);
        }

        Show(scene);
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
        var x = LabelX(gameTime.FrameCount);
        for (var row = 0; row < _labels.Length; row++)
            _labels[row].Position = new Vector3(x, Rows[row], 0f);
        if (Host.Count == 1)
            _camera.Position = new Vector3(x, 0f, CameraZ);
    }

    protected override void DisposeScene()
    {
    }
}

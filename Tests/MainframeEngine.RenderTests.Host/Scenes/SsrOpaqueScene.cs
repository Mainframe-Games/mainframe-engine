using System.Numerics;

namespace MainframeEngine.RenderTests.Host.Scenes;

using Color = System.Drawing.Color;

/// <summary>
/// Opaque screen-space reflections (ADR 0299): a glossy metal floor (PBR, roughness 0.1) with a rough strip (0.8) across
/// its right side, and a wide glowing slab standing on it behind both, under the procedural sky. Without SSR the floor
/// reflects the sky; with it the glossy floor in front of the slab shows the slab's colour, and the rough strip keeps the
/// sky's reflection. The device tier is High. Self-checked on captured frames (colour = the probe's red or green minus its other channels).
/// <c>--count</c>:
/// <list type="bullet">
/// <item>0: SSR on (red slab): the glossy probe is red, the rough probe as with SSR off.</item>
/// <item>1: SSR off: neither probe is red (the reference values are logged).</item>
/// <item>2: the main view shows a green slab and a <see cref="SubViewport"/> a red one, both with SSR: each view reflects
/// its own slab (its own chain and history).</item>
/// <item>3: SSR turns on at frame <see cref="EnableFrame"/>: that frame has no history (the sky's reflection), three
/// frames later the slab shows.</item>
/// <item>4: SSR on with TAA and a swaying camera (the allocation run).</item>
/// <item>5: SSR on at the Low tier, unchecked (the cost run's Low row).</item>
/// </list>
/// </summary>
public sealed class SsrOpaqueScene(HostOptions host) : RenderTestGame(host)
{
    /// <summary>The frame the checks capture (count 0–2).</summary>
    public const uint CheckFrame = 12;

    /// <summary>Count 3: the frame SSR is switched on.</summary>
    public const uint EnableFrame = 20;

    /// <summary>A probe showing the slab: its colour channel at least this far above the others (8-bit).</summary>
    public const float Shows = 40f;

    /// <summary>A probe not showing the slab: its colour channel at most this far above the others.</summary>
    public const float NotShown = 15f;

    private static readonly Vector3 CameraPosition = new(0f, 2f, 4f);
    private static readonly Vector3 CameraTarget = new(0f, 0.3f, -2f);
    private static readonly Vector3 GlossyProbe = new(-1.1f, 0f, -0.9f);
    private static readonly Vector3 RoughProbe = new(1.2f, 0f, -0.9f);

    private Camera3D _camera = null!;
    private Camera3D? _viewCamera;
    private SubViewport? _view;
    private PostProcessProfile _profile = null!;
    private bool _checking;
    private long _checkFrame;
    private (byte[] Pixels, int Width, int Height)? _viewCapture;
    private bool _viewPending;

    private bool SsrOn => Host.Count != 1;

    protected override void LoadScene()
    {
        // The desktop tier: Low's 32 iterations run out on the long grazing rays near the camera (those pixels keep the
        // sky's reflection, a noise-dependent pattern no golden should hold).
        Servers.Render!.WaterSsr = Host.Count == 5 ? WaterSsrQuality.Low : WaterSsrQuality.High;
        var scene = new Node3D { Name = nameof(SsrOpaqueScene) };
        _camera = new Camera3D { Name = "Camera", Position = CameraPosition, Current = true };
        _camera.LookAt(CameraTarget);
        scene.AddChild(_camera);
        _profile = AddWorld(scene, Host.Count == 2 ? Color.FromArgb(255, 16, 255, 24) : Color.FromArgb(255, 255, 24, 16));
        _profile.SsrEnabled = SsrOn && Host.Count != 3;

        if (Host.Count == 2)
        {
            var extent = Vulkan.SwapchainExtent;
            _view = new SubViewport
            {
                Name = "View",
                Width = (int)extent.Width / 2,
                Height = (int)extent.Height / 2,
                PostProcessing = true,
            };
            _viewCamera = new Camera3D { Name = "ViewCamera", Position = CameraPosition, Current = true };
            _viewCamera.LookAt(CameraTarget);
            _view.AddChild(_viewCamera);
            AddWorld(_view, Color.FromArgb(255, 255, 24, 16)).SsrEnabled = true;
            scene.AddChild(_view);
        }

        Tree.ChangeScene(scene);
    }

    // The floor, the rough strip, the glowing slab, the sun and the environment; returns the post profile.
    private static PostProcessProfile AddWorld(Node parent, Color slab)
    {
        parent.AddChild(new MeshInstance3D
        {
            Name = "Floor",
            Mesh = new PlaneMesh { Size = new Vector2(20f, 20f) },
            MaterialOverride = new StandardMaterial3D
            {
                ShadingMode = ShadingMode.Pbr,
                AlbedoColor = Color.FromArgb(255, 200, 200, 205),
                Metallic = 1f,
                Roughness = 0.1f,
            },
        });
        parent.AddChild(new MeshInstance3D
        {
            Name = "RoughStrip",
            Position = new Vector3(1.4f, 0.002f, -1f),
            Mesh = new PlaneMesh { Size = new Vector2(1.2f, 2.4f) },
            MaterialOverride = new StandardMaterial3D
            {
                ShadingMode = ShadingMode.Pbr,
                AlbedoColor = Color.FromArgb(255, 200, 200, 205),
                Metallic = 1f,
                Roughness = 0.8f,
            },
        });
        parent.AddChild(new MeshInstance3D
        {
            Name = "Slab",
            Position = new Vector3(0f, 1.5f, -2.4f),
            Mesh = new BoxMesh { Size = new Vector3(5f, 3f, 0.4f) },
            MaterialOverride = new StandardMaterial3D
            {
                AlbedoColor = Color.FromArgb(255, slab.R / 6, slab.G / 6, slab.B / 6),
                EmissionColor = slab,
                EmissionEnergy = 3f,
            },
        });
        var sun = new DirectionalLight3D { Name = "Sun", Energy = 0.6f };
        sun.LookAt(Vector3.Normalize(new Vector3(0.3f, -1f, 0.4f)));
        parent.AddChild(sun);
        var profile = new PostProcessProfile();
        parent.AddChild(new WorldEnvironment
        {
            Name = "Environment",
            Sky = new Sky { Mode = SkyEnvironmentType.Procedural },
            AmbientSource = AmbientSource.Sky,
            PostProcess = profile,
        });
        return profile;
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
        if (Host.Count == 3 && gameTime.FrameCount == EnableFrame)
            _profile.SsrEnabled = true;
        if (Host.Count == 4)
        {
            var angle = MathF.Sin(gameTime.FrameCount * 0.05f) * 0.3f;
            _camera.Position = new Vector3(MathF.Sin(angle) * 4f, 2f, MathF.Cos(angle) * 4f);
            _camera.LookAt(CameraTarget);
        }

        if (_view is not null && gameTime.FrameCount == CheckFrame)
            RequestViewCapture();
        if (_view is not null && gameTime.FrameCount == CheckFrame + 6)
            CheckView(); // the view's capture arrives a few frames later
        _checking = Host.Count is not (4 or 5) && Array.BinarySearch(Host.CaptureFrames, gameTime.FrameCount) >= 0;
        if (_checking)
            _checkFrame = (long)gameTime.FrameCount;
    }

    // Its own method: a lambda capturing a local of UpdateScene would allocate its closure on every call.
    private void RequestViewCapture()
    {
        _viewPending = true;
        _view!.CaptureImage(capture =>
        {
            _viewCapture = (capture.Pixels.ToArray(), capture.Width, capture.Height);
            _viewPending = false;
        });
    }

    protected override void OnFrameCaptured(FrameCapture capture)
    {
        base.OnFrameCaptured(capture);
        if (!_checking)
            return;
        _checking = false;
        var frame = _checkFrame;
        var aspect = (float)capture.Width / capture.Height;
        var glossy = Probe(capture.Pixels, capture.Width, capture.Height, _camera, aspect, GlossyProbe);
        var rough = Probe(capture.Pixels, capture.Width, capture.Height, _camera, aspect, RoughProbe);
        var main = Host.Count == 2 ? Green(glossy) : Red(glossy);
        Log.Info($"SSR opaque (count {Host.Count}, frame {frame}): glossy {glossy} ({main:F1}), rough {rough} ({Red(rough):F1})");
        switch (Host.Count)
        {
            case 0:
                if (main < Shows)
                    Fail($"SSR on: the glossy floor {glossy} does not reflect the red slab.");
                if (Red(rough) > NotShown)
                    Fail($"SSR on: the rough strip {rough} reflects the slab; it should keep the sky's reflection.");
                break;
            case 1:
                if (main > NotShown || Red(rough) > NotShown)
                    Fail($"SSR off: the floor reflects the slab (glossy {glossy}, rough {rough}).");
                break;
            case 2:
                if (main < Shows || Red(glossy) > NotShown)
                    Fail($"The main view's glossy floor {glossy} should reflect its green slab only.");
                break;
            case 3 when frame == EnableFrame:
                if (main > NotShown)
                    Fail($"Frame {frame}: SSR without a history reflects the slab ({glossy}); it should keep the sky's reflection.");
                break;
            case 3:
                if (main < Shows)
                    Fail($"Frame {frame}: SSR with a history does not reflect the slab ({glossy}).");
                break;
        }
    }

    private void CheckView()
    {
        if (_viewPending || _viewCapture is not { } view)
        {
            Fail("The sub-viewport's capture did not arrive.");
            return;
        }

        var aspect = (float)view.Width / view.Height;
        var glossy = Probe(view.Pixels, view.Width, view.Height, _viewCamera!, aspect, GlossyProbe);
        Log.Info($"SSR opaque sub-viewport: glossy {glossy} ({Red(glossy):F1})");
        if (Red(glossy) < Shows || Green(glossy) > NotShown)
            Fail($"The sub-viewport's glossy floor {glossy} should reflect its red slab only (its own history).");
    }

    private static float Red(Vector3 c) => c.X - MathF.Max(c.Y, c.Z);

    private static float Green(Vector3 c) => c.Y - MathF.Max(c.X, c.Z);

    // The mean colour of the 3 × 3 pixels around a world point seen by a camera.
    private Vector3 Probe(ReadOnlySpan<byte> pixels, int width, int height, Camera3D camera, float aspect, Vector3 world)
    {
        var render = camera.SyncRenderCamera(aspect);
        var clip = Vector4.Transform(new Vector4(world, 1f), render.ViewMatrix * render.ProjectionMatrix);
        var ndc = new Vector2(clip.X, clip.Y) / clip.W;
        var cx = (int)((ndc.X * 0.5f + 0.5f) * width);
        var cy = (int)((0.5f - ndc.Y * 0.5f) * height);
        if (clip.W <= 0f || cx < 1 || cy < 1 || cx >= width - 1 || cy >= height - 1)
        {
            Fail($"The probe {world} is off screen.");
            return default;
        }

        var sum = Vector3.Zero;
        for (var y = cy - 1; y <= cy + 1; y++)
        {
            for (var x = cx - 1; x <= cx + 1; x++)
            {
                var i = (y * width + x) * 4;
                sum += new Vector3(pixels[i], pixels[i + 1], pixels[i + 2]);
            }
        }

        return sum / 9f;
    }

    protected override void DisposeScene()
    {
    }
}

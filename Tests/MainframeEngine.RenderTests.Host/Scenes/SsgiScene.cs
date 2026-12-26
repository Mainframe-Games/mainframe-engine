using System.Numerics;

namespace MainframeEngine.RenderTests.Host.Scenes;

using MainframeEngine.Upgrade;
using Color = System.Drawing.Color;

/// <summary>
/// Screen-space global illumination (ADR 0444): a white floor in the sun with a red wall, a green wall and a white ball on
/// it. With it on the floor in front of each wall takes the wall's colour; without it both probes are as neutral as the
/// open floor. Self-checked on captured frames. <c>--count</c>:
/// <list type="bullet">
/// <item>0: on. 1: off (the reference).</item>
/// <item>2: on, with SSAO and contact shadows, which share the image at set 0 binding 5.</item>
/// <item>3: on from frame <see cref="EnableFrame"/>; off again at <see cref="DisableFrame"/>.</item>
/// <item>4: on with TAA and a swaying camera (the allocation run).</item>
/// </list>
/// </summary>
public sealed class SsgiScene(HostOptions host) : RenderTestGame(host)
{
    /// <summary>The frame the checks capture (count 0-2).</summary>
    public const uint CheckFrame = 12;

    /// <summary>Count 3: the frame it is switched on.</summary>
    public const uint EnableFrame = 10;

    /// <summary>Count 3: the frame it is switched off.</summary>
    public const uint DisableFrame = 20;

    /// <summary>A probe lit by a wall: red above green or green above red by at least this much (8-bit).</summary>
    public const float Shows = 8f;

    /// <summary>A probe that is not: at most this far.</summary>
    public const float NotShown = 4f;

    private static readonly Vector3 CameraPosition = new(0f, 2.2f, 5f);
    private static readonly Vector3 CameraTarget = new(0f, 0.6f, -1f);
    private static readonly Vector3 RedProbe = new(-1.6f, 0f, 1.1f);
    private static readonly Vector3 GreenProbe = new(1.6f, 0f, 1.1f);

    private Camera3D _camera = null!;
    private PostProcessProfile _profile = null!;
    private bool _checking;
    private uint _checkFrame;

    protected override void LoadScene()
    {
        var scene = new Node3D { Name = nameof(SsgiScene) };
        _camera = new Camera3D { Name = "Camera", Position = CameraPosition, Current = true };
        _camera.LookAt(CameraTarget);
        scene.AddChild(_camera);
        AddBox(scene, "Floor", new Vector3(0f, -0.1f, 0f), new Vector3(12f, 0.2f, 12f), Color.FromArgb(255, 220, 220, 220));
        AddBox(scene, "RedWall", new Vector3(-1.9f, 0.9f, -0.4f), new Vector3(0.2f, 1.8f, 2.6f), Color.FromArgb(255, 230, 20, 16));
        AddBox(scene, "GreenWall", new Vector3(1.9f, 0.9f, -0.4f), new Vector3(0.2f, 1.8f, 2.6f), Color.FromArgb(255, 20, 200, 24));
        scene.AddChild(new MeshInstance3D
        {
            Name = "Ball",
            Position = new Vector3(0f, 0.6f, -0.6f),
            Mesh = new SphereMesh { Radius = 0.6f, Height = 1.2f },
            MaterialOverride = Matte(Color.FromArgb(255, 220, 220, 220)),
        });
        // From behind the camera, high: both walls' inner sides get some of it.
        var sun = new DirectionalLight3D { Name = "Sun", Energy = 0.05f, CastsShadows = true, ContactShadows = Host.Count == 2 };
        sun.LookAt(Vector3.Normalize(new Vector3(0f, -0.8f, -1f)));
        scene.AddChild(sun);
        foreach (var x in (ReadOnlySpan<float>)[-1f, 1f])
        {
            // One lamp per wall, on the wall's inner side only.
            var lamp = new SpotLight3D { Name = x < 0f ? "RedLamp" : "GreenLamp", Position = new Vector3(-x * 0.6f, 1f, -0.2f), Energy = 4f, Range = 6f, InnerConeAngle = 16f, OuterConeAngle = 20f };
            lamp.LookAt(Vector3.Normalize(new Vector3(x, 0f, 0f)));
            scene.AddChild(lamp);
        }

        _profile = new PostProcessProfile { SsgiEnabled = Host.Count is not (1 or 3), SsaoEnabled = Host.Count == 2 };
        scene.AddChild(new WorldEnvironment
        {
            Name = "Environment",
            Sky = new Sky { Mode = SkyEnvironmentType.Procedural },
            AmbientSource = AmbientSource.Color,
            AmbientColor = Vector3.Zero,
            PostProcess = _profile,
        });
        Show(scene);
    }

    private static StandardMaterial3D Matte(Color albedo) => new() { ShadingMode = ShadingMode.Pbr, AlbedoColor = albedo, Roughness = 0.9f };

    private static void AddBox(Node parent, string name, Vector3 position, Vector3 size, Color albedo) => parent.AddChild(new MeshInstance3D
    {
        Name = name,
        Position = position,
        Mesh = new BoxMesh { Size = size },
        MaterialOverride = Matte(albedo),
    });

    protected override void UpdateScene(in GameTime gameTime)
    {
        if (Host.Count == 3)
            _profile.SsgiEnabled = gameTime.FrameCount is >= EnableFrame and < DisableFrame;
        if (Host.Count == 4)
        {
            var angle = MathF.Sin(gameTime.FrameCount * 0.05f) * 0.3f;
            _camera.Position = new Vector3(MathF.Sin(angle) * 5f, 2.2f, MathF.Cos(angle) * 5f);
            _camera.LookAt(CameraTarget);
        }

        _checking = Host.Count != 4 && Array.BinarySearch(Host.CaptureFrames, gameTime.FrameCount) >= 0;
        if (_checking)
            _checkFrame = (uint)gameTime.FrameCount;
    }

    protected override void OnFrameCaptured(FrameCapture capture)
    {
        base.OnFrameCaptured(capture);
        if (!_checking)
            return;
        _checking = false;
        var red = Probe(capture, RedProbe);
        var green = Probe(capture, GreenProbe);
        var redness = red.X - red.Y;
        var greenness = green.Y - green.X;
        Log.Info($"SSGI (count {Host.Count}, frame {_checkFrame}): beside the red wall {red} ({redness:F1}), beside the green {green} ({greenness:F1})");
        // The frame it is switched on has no history yet: nothing may change.
        var on = Host.Count is 0 or 2 || (Host.Count == 3 && _checkFrame is > EnableFrame and < DisableFrame);
        if (on && (redness < Shows || greenness < Shows))
            Fail($"Frame {_checkFrame}: the floor does not take the walls' colours (red {red}, green {green}).");
        if (!on && (redness > NotShown || greenness > NotShown))
            Fail($"Frame {_checkFrame}: the floor takes the walls' colours without screen-space GI (red {red}, green {green}).");
    }

    // The mean colour of the 5 × 5 pixels around a world point.
    private Vector3 Probe(in FrameCapture capture, Vector3 world)
    {
        var render = _camera.SyncRenderCamera((float)capture.Width / capture.Height);
        var clip = Vector4.Transform(new Vector4(world, 1f), render.ViewMatrix * render.ProjectionMatrix);
        var cx = (int)((clip.X / clip.W * 0.5f + 0.5f) * capture.Width);
        var cy = (int)((0.5f - clip.Y / clip.W * 0.5f) * capture.Height);
        if (clip.W <= 0f || cx < 2 || cy < 2 || cx >= capture.Width - 2 || cy >= capture.Height - 2)
        {
            Fail($"The probe {world} is off screen.");
            return default;
        }

        var sum = Vector3.Zero;
        for (var y = cy - 2; y <= cy + 2; y++)
        {
            for (var x = cx - 2; x <= cx + 2; x++)
            {
                var i = (y * capture.Width + x) * 4;
                sum += new Vector3(capture.Pixels[i], capture.Pixels[i + 1], capture.Pixels[i + 2]);
            }
        }

        return sum / 25f;
    }

    protected override void DisposeScene()
    {
    }
}

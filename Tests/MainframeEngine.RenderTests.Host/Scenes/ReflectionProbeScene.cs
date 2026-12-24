using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.RenderTests.Host.Scenes;

using MainframeEngine.Upgrade;
using Color = System.Drawing.Color;

/// <summary>
/// ADR 0307: a mirror sphere between a red wall (+X) and a green one (−X) over a grey floor, inside a box-projected
/// <see cref="ReflectionProbe3D"/>, under the procedural sky. Checks the sphere's right side reflects red and its left
/// side green (the capture's faces the right way round), and that the capture finished.
/// <c>--count 1</c>: no probe, so the sides reflect the sky (neither wall). <c>--count 2</c>: once captured, the red wall
/// turns blue and the probe is updated; the right side then reflects blue. <c>--count 3</c>: the probe re-captures every
/// frame (allocation gate).
/// </summary>
public sealed class ReflectionProbeScene(HostOptions host) : RenderTestGame(host)
{
    /// <summary>The frame the recapture (<c>--count 2</c>) starts on.</summary>
    public const int UpdateFrame = 12;

    private static readonly Vector3 RightPoint = 0.8f * Vector3.Normalize(new Vector3(0.8f, 0f, 0.6f));
    private static readonly Vector3 LeftPoint = RightPoint with { X = -RightPoint.X };

    private Camera3D _camera = null!;
    private ReflectionProbe3D? _probe;
    private MeshInstance3D _rightWall = null!;
    private int _capturesAtUpdate;

    protected override void LoadScene()
    {
        var scene = new Node3D { Name = nameof(ReflectionProbeScene) };
        _camera = new Camera3D { Name = "Camera", Position = new Vector3(0f, 0.3f, 3.2f) };
        _camera.LookAt(Vector3.Zero);
        scene.AddChild(_camera);

        var sky = new Sky { Mode = SkyEnvironmentType.Procedural, SunDirection = Vector3.Normalize(new Vector3(-0.3f, 0.7f, -0.5f)) };
        scene.AddChild(new WorldEnvironment { Name = "Environment", Sky = sky, AmbientSource = AmbientSource.Sky });
        var sun = new DirectionalLight3D { Name = "Sun", Position = new Vector3(0f, 5f, 0f), Energy = 1f };
        sun.LookAt(sun.Position - sky.SunDirection);
        scene.AddChild(sun);

        var wall = new BoxMesh { Size = new Vector3(0.2f, 6f, 12f) };
        _rightWall = new MeshInstance3D { Name = "Red", Position = new Vector3(3f, 2f, 0f), Mesh = wall, MaterialOverride = Flat(Color.FromArgb(255, 230, 30, 30)) };
        scene.AddChild(_rightWall);
        scene.AddChild(new MeshInstance3D { Name = "Green", Position = new Vector3(-3f, 2f, 0f), Mesh = wall, MaterialOverride = Flat(Color.FromArgb(255, 30, 210, 40)) });
        scene.AddChild(new MeshInstance3D
        {
            Name = "Floor",
            Position = new Vector3(0f, -1f, 0f),
            Mesh = new PlaneMesh { Size = new Vector2(6f, 12f) },
            MaterialOverride = new StandardMaterial3D { ShadingMode = ShadingMode.Pbr, AlbedoColor = Color.FromArgb(255, 120, 120, 120), Roughness = 0.9f },
        });
        scene.AddChild(new MeshInstance3D
        {
            Name = "Mirror",
            Mesh = new SphereMesh { Radius = 0.8f, Height = 1.6f, RadialSegments = 64, Rings = 32 },
            MaterialOverride = new StandardMaterial3D
            {
                ShadingMode = ShadingMode.Pbr,
                AlbedoColor = Color.FromArgb(255, 245, 245, 245),
                Metallic = 1f,
                Roughness = 0.05f,
            },
        });

        if (Host.Count != 1)
        {
            _probe = new ReflectionProbe3D { Name = "Probe", Extents = new Vector3(3f, 3f, 6f), BoxProjection = true, BlendDistance = 0.5f };
            scene.AddChild(_probe);
        }

        Show(scene);
    }

    private static StandardMaterial3D Flat(Color color) => new() { ShadingMode = ShadingMode.Unshaded, AlbedoColor = color };

    protected override void UpdateScene(in GameTime gameTime)
    {
        var frame = gameTime.FrameCount;
        if (_probe is null)
            return;
        ref var probe = ref Shown.Get<ReflectionProbe>(_probe);
        if (frame == 9 && probe.CaptureCount < 1)
            Fail($"the probe has not captured after 9 frames (captures: {probe.CaptureCount})");
        if (Host.Count == 2 && frame == UpdateFrame)
        {
            Shown.Get<MeshInstance>(_rightWall).Material = ResourceHandle.Of<Material>(Flat(Color.FromArgb(255, 40, 60, 240)));
            _capturesAtUpdate = probe.CaptureCount;
            probe.Update();
        }

        if (Host.Count == 2 && frame == UpdateFrame + 9 && probe.CaptureCount != _capturesAtUpdate + 1)
            Fail($"Update() did not re-capture within 9 frames (captures {probe.CaptureCount}, {_capturesAtUpdate} before)");
        if (Host.Count == 3)
            probe.Update();
    }

    protected override void OnFrameCaptured(FrameCapture capture)
    {
        base.OnFrameCaptured(capture);
        var aspect = (float)capture.Width / capture.Height;
        var right = Sample(capture, aspect, RightPoint);
        var left = Sample(capture, aspect, LeftPoint);
        Log.Info($"Reflection probe (count {Host.Count}): right {right}, left {left}");
        switch (Host.Count)
        {
            case 0:
                if (Dominance(right, 0) < 40f || Dominance(left, 1) < 40f)
                    Fail($"the mirror should reflect the red wall on its right ({right}) and the green one on its left ({left})");
                break;
            case 1:
                if (Dominance(right, 0) > 20f || Dominance(left, 1) > 20f)
                    Fail($"without a probe the mirror should reflect the sky, not the walls (right {right}, left {left})");
                break;
            case 2:
                if (Dominance(right, 2) < 40f || Dominance(left, 1) < 40f)
                    Fail($"after Update() the mirror should reflect the blue wall on its right ({right}) and green on its left ({left})");
                break;
        }
    }

    // How far channel `channel` stands above the other two (0–255).
    private static float Dominance(Vector3 c, int channel) => channel switch
    {
        0 => c.X - MathF.Max(c.Y, c.Z),
        1 => c.Y - MathF.Max(c.X, c.Z),
        _ => c.Z - MathF.Max(c.X, c.Y),
    };

    private Vector3 Sample(FrameCapture capture, float aspect, Vector3 world)
    {
        var render = _camera.SyncRenderCamera(aspect);
        var clip = Vector4.Transform(new Vector4(world, 1f), render.ViewMatrix * render.ProjectionMatrix);
        var ndc = new Vector2(clip.X, clip.Y) / clip.W;
        var cx = (int)((ndc.X * 0.5f + 0.5f) * capture.Width);
        var cy = (int)((0.5f - ndc.Y * 0.5f) * capture.Height);
        if (clip.W <= 0f || cx < 1 || cy < 1 || cx >= capture.Width - 1 || cy >= capture.Height - 1)
        {
            Fail($"the sample point {world} is off screen");
            return default;
        }

        var sum = Vector3.Zero;
        for (var y = cy - 1; y <= cy + 1; y++)
        {
            for (var x = cx - 1; x <= cx + 1; x++)
            {
                var i = (y * capture.Width + x) * 4;
                sum += new Vector3(capture.Pixels[i], capture.Pixels[i + 1], capture.Pixels[i + 2]);
            }
        }

        return sum / 9f;
    }

    protected override void DisposeScene()
    {
    }
}

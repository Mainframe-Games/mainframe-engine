using System.Numerics;

namespace MainframeEngine.RenderTests.Host.Scenes;

using MainframeEngine.Upgrade;
using Color = System.Drawing.Color;

/// <summary>
/// #486: water writes its depth after the view's other blended draws, so blended things under the surface still show. A
/// clear, flat, refracting pool (no bend) over a dark bed, seen from above, with 0.6 m under the surface: yellow bubbles
/// (a blended <see cref="GpuParticles3D"/>, drawn after every blended mesh), a green glass box nearer to the camera than
/// the pool's centre (sorted after the water) and an opaque red box (the control). Self-checks at frame 20: all three show
/// through the water. Golden at frame 20. <c>--count 1</c> hides the water (the probes' baseline).
/// </summary>
public sealed class WaterUnderwaterScene(HostOptions host) : RenderTestGame(host)
{
    public const uint CheckFrame = 20;
    private const float Depth = -0.6f;
    private static readonly Vector3 Bubbles = new(-1.1f, Depth, -0.4f), Glass = new(0f, Depth, 0.9f), Control = new(1.2f, Depth, -0.6f);
    private Camera3D _camera = null!;
    private uint _frame;

    protected override void LoadScene()
    {
        var scene = new Node3D { Name = nameof(WaterUnderwaterScene) };
        _camera = new Camera3D { Name = "Camera", Position = new Vector3(0f, 3.2f, 4.5f), Fov = 55f };
        _camera.LookAt(new Vector3(0f, -0.6f, -0.3f));
        scene.AddChild(_camera);
        scene.AddChild(new WorldEnvironment { Name = "Environment", AmbientColor = new Vector3(0.43f, 0.47f, 0.51f) });
        scene.AddChild(new MeshInstance3D
        {
            Name = "Bed",
            Mesh = new PlaneMesh { Size = new Vector2(12f, 12f) },
            Position = new Vector3(0f, -1.2f, 0f),
            MaterialOverride = new StandardMaterial3D { ShadingMode = ShadingMode.Unshaded, AlbedoColor = Color.FromArgb(255, 60, 70, 60) },
        });
        scene.AddChild(new MeshInstance3D
        {
            Name = "Water",
            Mesh = WaterSceneKit.Quad(-2.5f, 2.5f, -2.5f, 1.5f, 0f, 1.2f), // centre z = −0.5: farther than the glass
            Visible = Host.Count != 1,
            MaterialOverride = new WaterMaterial3D
            {
                RefractionEnabled = true,
                RefractionStrength = 0f,
                Absorption = new Vector3(0.1f, 0.1f, 0.1f),
                ScatterStrength = 0f,
                NormalStrength = 0f,
                FoamStrength = 0f,
                ShoreFoamDistance = 0f,
                SoftEdgeDistance = 0f,
                CausticsStrength = 0f,
                ScreenSpaceReflections = false,
            },
        });
        scene.AddChild(new GpuParticles3D
        {
            Name = "Bubbles",
            Position = Bubbles,
            Amount = 40,
            Lifetime = 1.5f,
            Preprocess = 2f,
            UseFixedSeed = true,
            Seed = 7,
            DrawPass1 = new QuadMesh { Size = new Vector2(0.25f, 0.25f) },
            MaterialOverride = new StandardMaterial3D
            {
                ShadingMode = ShadingMode.Unshaded,
                Transparency = AlphaMode.Blend,
                VertexColorUseAsAlbedo = true,
                BillboardMode = BillboardMode.Particles,
                AlbedoTexture = ParticleFx.SoftDisc(),
            },
            ProcessMaterial = new ParticleProcessMaterial
            {
                EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box,
                EmissionBoxExtents = new Vector3(0.4f, 0.05f, 0.4f),
                Direction = Vector3.UnitY,
                Spread = 5f,
                InitialVelocityMin = 0.1f,
                InitialVelocityMax = 0.2f, // ≤ 0.3 m up in a lifetime: they stay under the surface
                Gravity = Vector3.Zero,
                Color = new Vector4(1f, 1f, 0.2f, 1f),
            },
        });
        scene.AddChild(new MeshInstance3D
        {
            Name = "Glass",
            Mesh = new BoxMesh { Size = new Vector3(0.8f, 0.5f, 0.8f) },
            Position = Glass,
            MaterialOverride = new StandardMaterial3D { ShadingMode = ShadingMode.Unshaded, Transparency = AlphaMode.Blend, AlbedoColor = Color.FromArgb(170, 30, 255, 60) },
        });
        scene.AddChild(new MeshInstance3D
        {
            Name = "Control",
            Mesh = new BoxMesh { Size = new Vector3(0.8f, 0.5f, 0.8f) },
            Position = Control,
            MaterialOverride = new StandardMaterial3D { ShadingMode = ShadingMode.Unshaded, AlbedoColor = Color.FromArgb(255, 235, 30, 25) },
        });
        Show(scene);
    }

    protected override void UpdateScene(in GameTime gameTime) => _frame = gameTime.FrameCount;

    protected override void OnFrameCaptured(FrameCapture capture)
    {
        base.OnFrameCaptured(capture);
        if (_frame != CheckFrame)
            return;
        if (Probe(capture, Control, "the opaque box") is { } red && !(red.X - MathF.Max(red.Y, red.Z) > 60f))
            Fail($"The opaque box under the water is not red ({red}).");
        if (Probe(capture, Glass, "the glass box") is { } green && !(green.Y - MathF.Max(green.X, green.Z) > 40f))
            Fail($"The glass box under the water does not show ({green}): the water's depth cut a blended mesh drawn after it.");

        // Yellow pixels within 0.6 m of the emitter on screen (a bubble is 0.25 m; the bed and the water have none).
        if (WaterSceneKit.Pixel(_camera, capture, Bubbles) is not { } centre || WaterSceneKit.Pixel(_camera, capture, Bubbles + new Vector3(0.6f, 0f, 0f)) is not { } edge)
        {
            Fail("The bubbles are off screen.");
            return;
        }

        var radius = edge.X - centre.X;
        var yellow = 0;
        for (var y = Math.Max(centre.Y - radius, 0); y < Math.Min(centre.Y + radius, capture.Height); y++)
        {
            for (var x = Math.Max(centre.X - radius, 0); x < Math.Min(centre.X + radius, capture.Width); x++)
            {
                var i = (y * capture.Width + x) * 4;
                if (capture.Pixels[i] > 150 && capture.Pixels[i + 1] > 150 && capture.Pixels[i + 2] < 110)
                    yellow++;
            }
        }

        var area = 4 * radius * radius;
        Log.Info($"Underwater: {yellow} yellow pixels of {area} around the bubbles");
        if (yellow < area / 50)
            Fail($"Only {yellow} of {area} pixels around the bubbles are yellow: the water's depth cut the particles under it.");
    }

    private Vector3? Probe(FrameCapture capture, Vector3 world, string what)
    {
        if (WaterSceneKit.Pixel(_camera, capture, world) is { } p)
            return WaterSceneKit.Mean(capture, p.X, p.Y);
        Fail($"The probe at {what} is off screen.");
        return null;
    }

    protected override void DisposeScene()
    {
    }
}

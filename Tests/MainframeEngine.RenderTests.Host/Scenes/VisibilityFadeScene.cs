using System.Numerics;

namespace MainframeEngine.RenderTests.Host.Scenes;

using MainframeEngine.Upgrade;

using Color = System.Drawing.Color;

/// <summary>
/// #309: the dithered visibility-range fade (<see cref="VisibilityRangeFadeMode.Self"/>). A red box whose range ends at
/// the camera's distance and a blue stand-in whose range begins there, both with a 2 m margin, stand in the middle of
/// their bands in front of a green wall: they share the pixels between them (no green shows through) and cast one whole
/// shadow. A yellow sphere fades out alone (the wall shows through half of it) beside a white one that does not fade,
/// and a box past its band is not drawn. <c>taa</c> runs TAA, so the depth prepass dithers and the scene pass draws the
/// fading surfaces EQUAL.
/// </summary>
public sealed class VisibilityFadeScene(HostOptions host, bool taa = false) : RenderTestGame(host)
{
    /// <summary>The camera; the pair's centre is straight ahead of it.</summary>
    public static readonly Vector3 CameraPosition = new(0f, 1.5f, 0f);

    private static readonly Vector3 PairCentre = new(0f, 1f, -10f);

    protected override void LoadScene()
    {
        if (taa)
            Vulkan.AntiAliasing = AntiAliasing.Taa;
        var scene = new Node3D { Name = nameof(VisibilityFadeScene) };
        var camera = new Camera3D { Name = "Camera", Position = CameraPosition, Far = 100f };
        camera.LookAt(PairCentre);
        scene.AddChild(camera);

        scene.AddChild(new WorldEnvironment { Name = "Environment", Sky = new Sky { Mode = SkyEnvironmentType.Procedural } });
        var sun = new DirectionalLight3D { Name = "Sun", Position = new Vector3(0f, 10f, 0f), Energy = 1.2f };
        sun.LookAt(sun.Position + Vector3.Normalize(new Vector3(-0.45f, -0.8f, -0.4f)));
        scene.AddChild(sun);

        scene.AddChild(new MeshInstance3D
        {
            Name = "Floor",
            Position = new Vector3(0f, 0f, -10f),
            Mesh = new PlaneMesh { Size = new Vector2(40f, 40f) },
            MaterialOverride = Lit(Color.FromArgb(255, 150, 150, 145)),
        });
        scene.AddChild(new MeshInstance3D
        {
            Name = "Wall",
            Position = new Vector3(0f, 4f, -14f),
            Mesh = new BoxMesh { Size = new Vector3(24f, 8f, 0.4f) },
            MaterialOverride = Lit(Color.FromArgb(255, 40, 190, 60)),
        });

        // The pair: the same box at the same place, so both measure the same distance and keep complementary pixels.
        var distance = Vector3.Distance(CameraPosition, PairCentre);
        var box = new BoxMesh { Size = new Vector3(2f) };
        scene.AddChild(new MeshInstance3D
        {
            Name = "Shell",
            Position = PairCentre,
            Mesh = box,
            MaterialOverride = Lit(Color.FromArgb(255, 220, 40, 40)),
            VisibilityRangeEnd = distance,
            VisibilityRangeEndMargin = 2f,
            VisibilityRangeFadeMode = VisibilityRangeFadeMode.Self,
        });
        scene.AddChild(new MeshInstance3D
        {
            Name = "StandIn",
            Position = PairCentre,
            Mesh = box,
            MaterialOverride = Lit(Color.FromArgb(255, 40, 60, 220)),
            VisibilityRangeBegin = distance,
            VisibilityRangeBeginMargin = 2f,
            VisibilityRangeFadeMode = VisibilityRangeFadeMode.Self,
        });

        var sphere = new SphereMesh { Radius = 0.9f, Height = 1.8f };
        var fading = new Vector3(3.2f, 1f, -10f);
        scene.AddChild(new MeshInstance3D
        {
            Name = "Fading",
            Position = fading,
            Mesh = sphere,
            MaterialOverride = Lit(Color.FromArgb(255, 230, 200, 40)),
            VisibilityRangeEnd = Vector3.Distance(CameraPosition, fading),
            VisibilityRangeEndMargin = 2f,
            VisibilityRangeFadeMode = VisibilityRangeFadeMode.Self,
        });
        scene.AddChild(new MeshInstance3D
        {
            Name = "Whole",
            Position = new Vector3(-3.2f, 1f, -10f),
            Mesh = sphere,
            MaterialOverride = Lit(Color.FromArgb(255, 235, 235, 235)),
            VisibilityRangeEnd = 30f,
            VisibilityRangeEndMargin = 2f,
            VisibilityRangeFadeMode = VisibilityRangeFadeMode.Self,
        });
        scene.AddChild(new MeshInstance3D
        {
            Name = "PastItsBand",
            Position = new Vector3(0f, 3f, -10f),
            Mesh = new BoxMesh { Size = new Vector3(1f) },
            VisibilityRangeEnd = 5f,
            VisibilityRangeEndMargin = 1f,
            VisibilityRangeFadeMode = VisibilityRangeFadeMode.Self,
        });

        Show(scene);
    }

    private static StandardMaterial3D Lit(Color color) => new() { ShadingMode = ShadingMode.BlinnPhong, AlbedoColor = color, Specular = 0.1f };

    protected override void UpdateScene(in GameTime gameTime)
    {
        if (gameTime.FrameCount != 4)
            return;
        var stats = Servers.Render!.MeshStats;
        if (stats.FadingSurfaceInstances != 3)
            Fail($"{stats.FadingSurfaceInstances} surface instances faded, not 3 (the pair and the yellow sphere)");
        if (stats.OutOfRange != 1)
            Fail($"{stats.OutOfRange} instances out of range, not 1 (the box past its band)");
    }

    protected override void DisposeScene()
    {
    }
}

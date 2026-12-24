using System.Numerics;

namespace MainframeEngine.RenderTests.Host.Scenes;

using MainframeEngine.Upgrade;

/// <summary>
/// Volumetric fog (ADR 0171): uniform fog under a wide roof with a square hole, lit by a high sun, seen from under the roof
/// against an unshaded black wall beyond the fog's length. The sun reaches the air only through the hole, so a slanted
/// beam stands in shadowed fog (the sun is off screen, above and behind the roof); a little sky ambient lights the shadowed
/// fog. <c>--count</c>: 0 the fog with temporal reprojection; 1 no volumetric fog; 2 the fog with the camera swinging
/// left and right (the allocation run); 3 the fog without temporal reprojection; 4 the fog at
/// <see cref="VolumetricFogQuality.Medium"/> (G8e.3, ADR 0276: quarter resolution, 12 steps).
/// </summary>
public sealed class VolumetricFogScene(HostOptions host) : ShadowSceneBase(host)
{
    /// <summary>The image row (fraction of the height from the top) the tests measure: rays a few degrees above the
    /// horizon that stay under the roof over the whole fog length.</summary>
    public const float MeasureRow = 0.44f;

    protected override bool HasSky => true;

    protected override void Build(Node3D scene)
    {
        Camera.Position = new Vector3(0f, 3f, 15f);
        Camera.LookAt(new Vector3(0f, 3.4f, 0f));
        Camera.Fov = 60f;

        scene.AddChild(new MeshInstance3D { Name = "Floor", Mesh = new PlaneMesh { Size = new Vector2(200, 200) }, MaterialOverride = Plain(40, 40, 40, 0f) });
        // A roof 8 m up with a 3 × 3 m hole above (0, −8): four slabs around it.
        var roof = Plain(60, 60, 60, 0f);
        AddSlab(scene, roof, "RoofWest", new Vector3(-31.5f, 8.25f, 0f), new Vector3(60f, 0.5f, 120f));
        AddSlab(scene, roof, "RoofEast", new Vector3(31.5f, 8.25f, 0f), new Vector3(60f, 0.5f, 120f));
        AddSlab(scene, roof, "RoofNorth", new Vector3(0f, 8.25f, -39.75f), new Vector3(3f, 0.5f, 63.5f));
        AddSlab(scene, roof, "RoofSouth", new Vector3(0f, 8.25f, 26.75f), new Vector3(3f, 0.5f, 66.5f));
        scene.AddChild(new MeshInstance3D
        {
            Name = "Backdrop",
            Position = new Vector3(0f, 4f, -32f),
            Mesh = new BoxMesh { Size = new Vector3(120f, 8f, 1f) },
            MaterialOverride = new StandardMaterial3D { AlbedoColor = System.Drawing.Color.Black, ShadingMode = ShadingMode.Unshaded },
        });

        // Light travelling down and towards the camera (+Z) a little: the beam leans towards it.
        var sun = Sun(new Vector3(0.25f, -1f, 0.35f), energy: 16f);
        sun.ShadowMaxDistance = 80f;
        scene.AddChild(sun);

        Environment.AmbientSource = AmbientSource.Sky;
        Environment.VolumetricFogEnabled = Host.Count != 1;
        Environment.VolumetricFogDensity = 0.06f;
        Environment.VolumetricFogAnisotropy = 0.3f;
        Environment.VolumetricFogLength = 40f;
        Environment.VolumetricFogAmbientInject = 0.05f;
        Environment.VolumetricFogNoiseStrength = 0.3f;
        Environment.VolumetricFogTemporalReprojectionEnabled = Host.Count != 3;
        if (Servers.Render is { } render)
            render.VolumetricFogQuality = Host.Count == 4 ? VolumetricFogQuality.Medium : VolumetricFogQuality.High;
    }

    private static void AddSlab(Node3D scene, StandardMaterial3D material, string name, Vector3 position, Vector3 size) =>
        scene.AddChild(new MeshInstance3D { Name = name, Position = position, Mesh = new BoxMesh { Size = size }, MaterialOverride = material });

    protected override void UpdateScene(in GameTime gameTime)
    {
        if (Host.Count != 2)
            return;
        // ±12° of yaw over 4 s: the history reprojects every frame.
        var yaw = 12f * MathF.Sin(gameTime.FrameCount * MathF.Tau / 240f);
        Camera.RotationDegrees = new Vector3(Camera.RotationDegrees.X, yaw, 0f);
    }
}

/// <summary>
/// Volumetric fog from a strategy camera (#310): 1500 m up, looking down at a ground haze that thins above 0 m (height
/// density 0.01/m), with a 400 m march and the analytic fog off, so only the march draws fog. Tall pillars cast shadow
/// shafts through the haze from a low sun that is off screen. <c>--count</c>: 0 the march starts below 250 m (it covers
/// the haze); 1 no start height (the march spends its length in the empty air under the camera); 2 no volumetric fog.
/// </summary>
public sealed class VolumetricFogHighScene(HostOptions host) : ShadowSceneBase(host)
{
    protected override bool HasSky => true;

    protected override void Build(Node3D scene)
    {
        Camera.Far = 6000f;
        Camera.Fov = 50f;
        Camera.Position = new Vector3(0f, 1500f, 700f);
        Camera.LookAt(Vector3.Zero);

        scene.AddChild(new MeshInstance3D { Name = "Ground", Mesh = new PlaneMesh { Size = new Vector2(6000, 6000) }, MaterialOverride = Plain(60, 70, 55, 0f) });
        var pillar = Plain(90, 90, 90, 0f);
        for (var i = 0; i < 5; i++)
        {
            var x = -400f + 200f * i;
            var z = -150f + 75f * (i % 2);
            scene.AddChild(new MeshInstance3D
            {
                Name = $"Pillar{i}",
                Position = new Vector3(x, 150f, z),
                Mesh = new BoxMesh { Size = new Vector3(24f, 300f, 24f) },
                MaterialOverride = pillar,
            });
        }

        // A low sun from behind the camera's left: long shadows through the haze, never on screen.
        var sun = Sun(new Vector3(0.6f, -0.45f, -0.5f), energy: 6f);
        sun.ShadowMaxDistance = 3000f;
        scene.AddChild(sun);

        Environment.AmbientSource = AmbientSource.Sky;
        Environment.FogEnabled = false; // the march alone: count 1 shows what it misses
        Environment.FogHeight = 0f;
        Environment.FogHeightDensity = 0.01f;
        Environment.VolumetricFogEnabled = Host.Count != 2;
        Environment.VolumetricFogDensity = 0.004f;
        Environment.VolumetricFogAnisotropy = 0.4f;
        Environment.VolumetricFogLength = 400f;
        Environment.VolumetricFogDetailSpread = 1f;
        Environment.VolumetricFogAmbientInject = 0.3f;
        Environment.VolumetricFogStartHeightEnabled = Host.Count == 0;
        Environment.VolumetricFogStartHeight = 250f;
    }
}

/// <summary>
/// Volumetric fog with a start height through the day (#486): a camera 670 m up pitched 48° down over an
/// <see cref="Ocean3D"/>, height fog with aerial perspective, a physical sky with a night glow and a
/// <see cref="DayNightCycle"/> (latitude 40, day 296: the sun sets near 17:20). <c>--count</c> is 10 × the hour's index in
/// <see cref="Hours"/> + the mode: 0 the march with <see cref="WorldEnvironment.VolumetricFogAnalyticLight"/> 1, 1 the
/// analytic fog alone, 2 the march as before (analytic light 0), 3 that with ambient inject 1. + 100: an opaque ground at
/// sea level and no ocean. + 200: the ocean over a bed 400 m down instead of 40 (the march ends at the water's surface,
/// which writes depth, so the bed's depth must not matter).
/// </summary>
public sealed class VolumetricFogNightScene(HostOptions host) : RenderTestGame(host)
{
    /// <summary>The hours <c>--count</c> / 10 picks: night first (the golden), then noon and dusk.</summary>
    public static ReadOnlySpan<float> Hours => [19f, 12f, 17f, 17.25f, 17.5f, 18f, 6f];

    protected override void LoadScene()
    {
        var mode = Host.Count % 10;
        Vulkan.Exposure = 6f; // the dusk and night haze well above 8-bit black
        var scene = new Node3D { Name = nameof(VolumetricFogNightScene) };
        var camera = new Camera3D { Name = "Camera", Position = new Vector3(0f, 670f, 0f), Fov = 50f, Near = 0.5f, Far = 60_000f };
        var pitch = float.DegreesToRadians(-48f);
        camera.Rotation = Transform3D.BasisLookingAlong(new Vector3(0f, MathF.Sin(pitch), -MathF.Cos(pitch)), Vector3.UnitY).GetRotation();
        scene.AddChild(camera);

        scene.AddChild(new MeshInstance3D
        {
            Name = "SeaFloor",
            Position = new Vector3(0f, Host.Count >= 200 ? -400f : Host.Count >= 100 ? 0f : -40f, 0f),
            Mesh = new PlaneMesh { Size = new Vector2(40_000f, 40_000f) },
            MaterialOverride = new StandardMaterial3D { AlbedoColor = System.Drawing.Color.FromArgb(255, 60, 70, 80), Roughness = 0.9f },
        });
        if (Host.Count is < 100 or >= 200)
            scene.AddChild(new Ocean3D { Name = "Ocean", Material = OceanSurface.CreateDefaultMaterial() });

        // The environment before the cycle: the cycle reads the world's environment when it is ready.
        scene.AddChild(new WorldEnvironment
        {
            Name = "Environment",
            Sky = new Sky { Mode = SkyEnvironmentType.Physical, NightSkyEnergy = 0.15f },
            AmbientSource = AmbientSource.Sky,
            ReflectedLightSource = ReflectedLightSource.Sky,
            FogEnabled = true,
            FogDensity = 0.00025f,
            FogAerialPerspective = 0.6f,
            FogSunScatter = 0.35f,
            FogHeight = 0f,
            FogHeightDensity = 1f / 150f,
            VolumetricFogEnabled = mode != 1,
            VolumetricFogDensity = 0.00025f,
            VolumetricFogLength = 1500f,
            VolumetricFogStartHeightEnabled = true,
            VolumetricFogStartHeight = 450f,
            VolumetricFogAmbientInject = mode == 3 ? 1f : 0f,
            VolumetricFogAnalyticLight = mode == 0 ? 1f : 0f,
        });
        scene.AddChild(new DayNightCycle
        {
            Name = "Cycle",
            Latitude = 40f,
            DayOfYear = 296,
            TimeOfDay = Hours[Math.Clamp(Host.Count % 100 / 10, 0, Hours.Length - 1)],
            DayLengthSeconds = 0f,
            MoonEnergy = 0.35f,
            NightAmbientFloor = 0.35f,
        });
        Show(scene);
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
    }

    protected override void DisposeScene()
    {
    }
}

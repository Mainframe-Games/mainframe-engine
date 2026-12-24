using System.Numerics;

namespace MainframeEngine.RenderTests.Host.Scenes;

using MainframeEngine.Upgrade;

using Color = System.Drawing.Color;

/// <summary>
/// Clouds on the physical sky (ADR 0297): a grey ground with a white box under a <see cref="DayNightCycle"/> (latitude 40,
/// day 172), the camera 1.7 m up looking west and 15° up with an 80° lens, sky ambient, fixed exposure, a fixed
/// <see cref="Sky.CloudOffset"/> and no wind. <c>--count</c> picks a variant (<see cref="Variants"/>): the hour, the
/// coverage, the camera (on the ground, above the layer, straight down), fog, shadow maps and what runs every frame.
/// <c>clouds-volumetric</c> is the same scene in the Volumetric tier (<see cref="CloudQuality.Volumetric"/>; the plain
/// name runs the Layer tier).
/// </summary>
public sealed class CloudsScene(HostOptions host, CloudQuality quality = CloudQuality.Layer) : RenderTestGame(host)
{
    public const float NoonHours = 12f, SunsetHours = 19.25f, NightHours = 3f;

    /// <summary>Where the camera is.</summary>
    public enum View
    {
        /// <summary>1.7 m up, looking west and 15° up.</summary>
        Ground,

        /// <summary>2000 m above the layer's top (5000 m), looking 45° down, with an island and a tower through the layer.</summary>
        Above,

        /// <summary>Inside the layer (at its middle), looking west.</summary>
        Inside,

        /// <summary>1000 m up looking straight down at the sunlit ground (linear tonemap, sun overhead, no ambient).</summary>
        TopDown,

        /// <summary>1.7 m up, looking west and 3° up: the distant clouds down to the horizon.</summary>
        Horizon,

        /// <summary>150 m up, looking west and 12° down: the clouds fill the top third (issue #297's view).</summary>
        Sea,
    }

    /// <summary>One <c>--count</c>.</summary>
    public readonly record struct Variant(float Hours, float Coverage, View View = View.Ground, bool Enabled = true,
        bool Fog = false, bool NoShadowMaps = false, bool Animate = false, bool Drift = false, float Scale = 0f, bool Pan = false,
        float Base = 0f, float Thickness = 0f);

    /// <summary>The variants by <c>--count</c>.</summary>
    public static readonly Variant[] Variants =
    [
        new(NoonHours, 0.5f),                                   // 0 noon (golden)
        new(SunsetHours, 0.5f),                                 // 1 sunset (golden)
        new(NightHours, 0.5f),                                  // 2 night (golden)
        new(NoonHours, 0f),                                     // 3 noon, coverage 0
        new(NoonHours, 0.5f, Enabled: false),                   // 4 noon, clouds off
        new(NoonHours, 1f),                                     // 5 noon overcast
        new(NightHours, 1f),                                    // 6 night overcast
        new(NightHours, 0f),                                    // 7 night, coverage 0
        new(NoonHours, 1f, Fog: true),                          // 8 noon overcast with volumetric fog
        new(NoonHours, 0f, Fog: true),                          // 9 noon clear with volumetric fog
        new(NoonHours, 0.5f, View.Above),                       // 10 above the layer
        new(NoonHours, 0.5f, View.Above, Enabled: false),       // 11 above, clouds off
        new(NoonHours, 0.5f, Animate: true),                    // 12 coverage, wind and the cycle every frame (allocation run)
        new(NoonHours, 0.5f, Drift: true),                      // 13 500 m of drift over 300 frames (capture re-bakes)
        new(NoonHours, 0.5f, View.TopDown),                     // 14 the shadow, against CloudField
        new(NoonHours, 1f, NoShadowMaps: true),                 // 15 overcast without shadow maps, shadow opacity 0
        new(NoonHours, 0.5f, View.Inside),                      // 16 inside the layer
        new(SunsetHours, 0.5f, View.Above),                     // 17 above the layer at sunset
        new(NoonHours, 0.4f, View.Horizon, Scale: 700f),        // 18 the Demo's clouds down to the horizon (stability)
        new(NoonHours, 0.4f, View.Horizon, Scale: 700f, Pan: true), // 19 the same, panning 2°/s with a 40 m/s wind (the Demo's)
        new(NoonHours, 0.4f, View.Sea, Scale: 900f, Base: 1900f, Thickness: 700f), // 20 small low cumulus from 150 m (edges, #297)
        new(NoonHours, 0.5f, View.TopDown, Scale: LatticeScale),  // 21 the shadow over many scale units (no wedges, #299)
    ];

    /// <summary>The fixed drift offset of every still variant (m).</summary>
    public static readonly Vector2 Offset = new(1700f, -900f);

    /// <summary>The <see cref="View.TopDown"/> camera's height (m) and vertical field of view (degrees).</summary>
    public const float TopDownHeight = 1000f, TopDownFov = 60f;

    /// <summary>The <see cref="View.TopDown"/> variant's cloud scale (m): finer than the default, so the frame shows edges.</summary>
    public const float TopDownScale = 250f;

    /// <summary>Variant 21's cloud scale (m): about 25 scale units across the <see cref="View.TopDown"/> frame.</summary>
    public const float LatticeScale = 60f;

    /// <summary>Frames of the <see cref="Variant.Drift"/> run and the drift over them (m).</summary>
    public const int DriftFrames = 300;

    public const float DriftMeters = 500f;

    private Variant _variant;
    private Camera3D _camera = null!;
    private Sky _sky = null!;
    private WorldEnvironment _environment = null!;
    private DayNightCycle? _cycle;
    private int _bakesAtDriftStart = -1;

    protected override void LoadScene()
    {
        _variant = Variants[Math.Clamp(Host.Count, 0, Variants.Length - 1)];
        var v = _variant;
        if (Servers.Render is { } render)
        {
            render.CloudQuality = quality;
            if (v.NoShadowMaps)
                render.ShadowsEnabled = false;
        }

        var scene = new Node3D { Name = nameof(CloudsScene) };
        var camera = _camera = new Camera3D { Name = "Camera", Fov = 80f, Far = 60000f };
        switch (v.View)
        {
            case View.Above:
                camera.Position = new Vector3(0f, 5000f, 0f);
                camera.Rotation = Look(new Vector3(-1f, -1f, 0f));
                break;
            case View.Inside:
                camera.Position = new Vector3(0f, 2250f, 0f);
                camera.Rotation = Look(new Vector3(-1f, 0.05f, 0f));
                break;
            case View.TopDown:
                camera.Position = new Vector3(0f, TopDownHeight, 0f);
                camera.Fov = TopDownFov;
                camera.Rotation = Transform3D.BasisLookingAlong(-Vector3.UnitY, -Vector3.UnitZ).GetRotation();
                break;
            case View.Horizon:
                camera.Position = new Vector3(0f, 1.7f, 0f);
                camera.Rotation = Look(new Vector3(-MathF.Cos(float.DegreesToRadians(3f)), MathF.Sin(float.DegreesToRadians(3f)), 0f));
                break;
            case View.Sea:
                camera.Position = new Vector3(0f, 150f, 0f);
                camera.Rotation = Look(new Vector3(-MathF.Cos(float.DegreesToRadians(12f)), -MathF.Sin(float.DegreesToRadians(12f)), 0f));
                break;
            default:
                camera.Position = new Vector3(0f, 1.7f, 0f);
                var pitch = float.DegreesToRadians(15f);
                camera.Rotation = Look(new Vector3(-MathF.Cos(pitch), MathF.Sin(pitch), 0f));
                break;
        }

        scene.AddChild(camera);

        var topDown = v.View == View.TopDown;
        scene.AddChild(new MeshInstance3D
        {
            Name = "Ground",
            Mesh = new PlaneMesh { Size = new Vector2(40000f, 40000f) },
            MaterialOverride = topDown
                ? new StandardMaterial3D { AlbedoColor = Color.White, ShadingMode = ShadingMode.BlinnPhong, Specular = 0f }
                : new StandardMaterial3D { AlbedoColor = Color.FromArgb(255, 150, 150, 150), Roughness = 0.9f },
        });
        if (!topDown)
        {
            scene.AddChild(new MeshInstance3D
            {
                Name = "Box",
                Position = new Vector3(-15f, 2f, 0f),
                Mesh = new BoxMesh { Size = new Vector3(4f, 4f, 4f) },
                MaterialOverride = new StandardMaterial3D { AlbedoColor = Color.FromArgb(255, 225, 225, 220), Roughness = 0.8f },
            });
        }

        if (v.Fog)
        {
            // A black, unlit-looking wall 30 m ahead: in front of it the frame is the fog's own light (CloudTests).
            scene.AddChild(new MeshInstance3D
            {
                Name = "Wall",
                Position = new Vector3(-30f, 10f, 0f),
                Mesh = new BoxMesh { Size = new Vector3(1f, 20f, 100f) },
                MaterialOverride = new StandardMaterial3D { AlbedoColor = Color.Black, ShadingMode = ShadingMode.BlinnPhong, Specular = 0f },
            });
        }

        if (v.View == View.Above)
        {
            // An island 3 km west-ahead and a tower on it whose top (6 km) rises through the layer (1.5–3 km).
            var green = new StandardMaterial3D { AlbedoColor = Color.FromArgb(255, 90, 140, 80), Roughness = 0.9f };
            scene.AddChild(new MeshInstance3D
            {
                Name = "Island",
                Position = new Vector3(-5000f, 100f, 0f),
                Mesh = new BoxMesh { Size = new Vector3(2400f, 200f, 2400f) },
                MaterialOverride = green,
            });
            scene.AddChild(new MeshInstance3D
            {
                Name = "Tower",
                Position = new Vector3(-5000f, 3000f, 0f),
                Mesh = new BoxMesh { Size = new Vector3(300f, 6000f, 300f) },
                MaterialOverride = new StandardMaterial3D { AlbedoColor = Color.FromArgb(255, 200, 80, 60), Roughness = 0.8f },
            });
        }

        _sky = new Sky
        {
            Mode = SkyEnvironmentType.Physical,
            NightSkyEnergy = 0.1f,
            StarsEnergy = 8f,
            CloudsEnabled = v.Enabled,
            CloudCoverage = v.Coverage,
            CloudWindSpeed = v.Animate ? 30f : v.Pan ? 40f : 0f,
            CloudOffset = Offset,
            CloudScale = v.Scale > 0f ? v.Scale : topDown ? TopDownScale : 4000f,
            CloudBaseHeight = v.Base > 0f ? v.Base : 1500f,
            CloudThickness = v.Thickness > 0f ? v.Thickness : 1500f,
        };
        _environment = new WorldEnvironment
        {
            Name = "Environment",
            Sky = _sky,
            AmbientSource = topDown ? AmbientSource.Color : AmbientSource.Sky,
            AmbientColor = topDown ? Vector3.Zero : LightEnvironment.DefaultAmbientColor,
            AmbientEnergy = topDown ? 0f : 1f,
            ReflectedLightSource = topDown ? ReflectedLightSource.Disabled : ReflectedLightSource.Background,
            WindDirection = new Vector3(1f, 0f, 0.3f),
            VolumetricFogEnabled = v.Fog,
            VolumetricFogDensity = 0.02f,
            VolumetricFogLength = 60f,
            VolumetricFogAnisotropy = 0.3f,
            PostProcess = topDown ? new PostProcessProfile { Tonemapper = Tonemapper.Linear } : null,
        };
        scene.AddChild(_environment);

        if (topDown)
        {
            // The sun straight overhead at illuminance 1 on a white Lambert ground: a pixel is the shadow, sRGB-encoded.
            scene.AddChild(new DirectionalLight3D
            {
                Name = "Sun",
                Rotation = Transform3D.BasisLookingAlong(-Vector3.UnitY, -Vector3.UnitZ).GetRotation(),
                Energy = 1f,
                Color = Vector3.One,
                CastsShadows = false,
            });
        }
        else
        {
            _cycle = new DayNightCycle
            {
                Name = "Cycle",
                Latitude = 40f,
                DayOfYear = 172,
                TimeOfDay = v.Hours,
                DayLengthSeconds = v.Animate ? 4f : 0f,
                MoonEnergy = 0.6f,
            };
            scene.AddChild(_cycle);
            if (v.NoShadowMaps)
                _cycle.Sun.ShadowOpacity = 0f;
        }

        Show(scene);
    }

    private static Quaternion Look(Vector3 forward) =>
        Transform3D.BasisLookingAlong(Vector3.Normalize(forward), Vector3.UnitY).GetRotation();

    protected override void UpdateScene(in GameTime gameTime)
    {
        var frame = gameTime.FrameCount;
        if (_variant.Animate)
        {
            // Clear to overcast and back every 2 s; the wind drifts the layer and the cycle steps the sun.
            _sky.CloudCoverage = 0.5f + 0.5f * MathF.Sin(frame * MathF.Tau / 120f);
        }

        if (_variant.Pan)
        {
            // 2° a second at 60 frames a second, by frame (deterministic).
            var yaw = float.DegreesToRadians(2f / 60f * frame);
            var pitch = float.DegreesToRadians(3f);
            _camera.Rotation = Look(new Vector3(-MathF.Cos(pitch) * MathF.Cos(yaw), MathF.Sin(pitch), -MathF.Cos(pitch) * MathF.Sin(yaw)));
        }

        if (_variant.Drift)
        {
            const uint start = 20;
            if (frame < start)
                return;
            if (frame == start)
                _bakesAtDriftStart = ActiveEnvironment?.Radiance?.BakeCount ?? -1;
            var step = Math.Min(frame - start, (uint)DriftFrames);
            _sky.CloudOffset = Offset + new Vector2(DriftMeters * step / DriftFrames, 0f);
            if (frame == start + DriftFrames + 10)
            {
                var bakes = (ActiveEnvironment?.Radiance?.BakeCount ?? 0) - _bakesAtDriftStart;
                Console.WriteLine($"[clouds] capture re-bakes over {DriftMeters} m of drift: {bakes}");
                if (_bakesAtDriftStart < 0 || bakes < 1 || bakes > 3)
                    Fail($"{DriftMeters} m of drift re-baked the capture {bakes} times (start {_bakesAtDriftStart}); expected 1–3 (one per 250 m)");
            }
        }
    }

    protected override void DisposeScene()
    {
    }
}

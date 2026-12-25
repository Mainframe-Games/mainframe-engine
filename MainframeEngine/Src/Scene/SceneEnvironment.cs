using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// How a 3D world looks: its sky, ambient and reflected light, wind and fog, and the post-processing it asks the renderer for (Godot's
/// <c>Environment</c>). A game of systems gives its world one as a resource, <c>world.SetResource(new SceneEnvironment { ... })</c>, and a
/// system changes it through <c>ResMut&lt;SceneEnvironment&gt;</c>; a scene has it in a <see cref="WorldEnvironment"/> node
/// (docs/rendering/camera-and-environment-of-entities.md). The render server builds the sky's <see cref="SkyEnvironment"/> on first use and
/// rebuilds it when the sky's mode or images change. A physical sky's sun is the world's first directional light (ADR 0154). With a sky,
/// PBR materials reflect it and <see cref="AmbientSource"/> can light the world with it: the render server captures it into image-based
/// lighting cubes (<see cref="SkyRadiance"/>, ADR 0150) when it changes.
/// </summary>
public sealed class SceneEnvironment : Resource, IRenderResourceOwner
{
    private Vector3 _ambientColor = LightEnvironment.DefaultAmbientColor;
    private SkyEnvironment? _skyEnvironment;
    private RenderServer? _server;
    private SkyEnvironmentType _builtMode;
    private string? _builtPanorama;
    private string[]? _builtFaces;
    private SkyRadiance? _radiance;

    /// <summary>The world it is shown in; null while it is in none.</summary>
    internal World3D? World { get; set; }

    /// <summary>The sky drawn behind everything; null draws no sky (the clear color shows).</summary>
    [Export]
    public Sky? Sky { get; set; }

    /// <summary>
    /// Ambient light color for every lit surface in the world, authored in sRGB (converted to linear by the
    /// <see cref="LightEnvironment"/>). Defaults to <see cref="LightEnvironment.DefaultAmbientColor"/>.
    /// </summary>
    [Export]
    public Vector3 AmbientColor
    {
        get => _ambientColor;
        set
        {
            _ambientColor = value;
            if (World is { } world && ReferenceEquals(world.ActiveEnvironment, this))
                world.Lights.AmbientColor = value;
        }
    }

    /// <summary>
    /// Where ambient light comes from (Godot's <c>ambient_light_source</c>): <see cref="AmbientColor"/> (the default) or
    /// the sky's irradiance. Applies to Blinn-Phong and PBR materials alike.
    /// </summary>
    [Export]
    public AmbientSource AmbientSource { get; set; }

    /// <summary>Scales the ambient light, colour or sky (Godot's <c>ambient_light_energy</c>).</summary>
    [Export(Range = "0,16,0.01")]
    public float AmbientEnergy { get; set; } = 1f;

    /// <summary>
    /// Where PBR reflections come from (Godot's <c>reflected_light_source</c>): by default the sky, captured into a
    /// prefiltered cube; without a sky, a uniform environment of the ambient colour.
    /// </summary>
    [Export]
    public ReflectedLightSource ReflectedLightSource { get; set; }

    /// <summary>
    /// The post-processing look (ADR 0169): tonemap, auto exposure, glow, light shafts, SSAO and the colour adjustments —
    /// a <c>.mfres</c> shared between scenes, or inline. Null: the engine's own tonemap and no effects.
    /// </summary>
    [ExportGroup("Post-Processing")]
    [Export]
    public PostProcessProfile? PostProcess { get; set; }

    /// <summary>
    /// The world's lens (Godot's <c>camera_attributes</c>, ADR 0168): depth of field and film effects. A
    /// <see cref="Camera3D.Attributes"/> on the current camera replaces it.
    /// </summary>
    [Export]
    public CameraAttributesPractical? CameraAttributes { get; set; }

    /// <summary>How the 2D canvas looks: its tint and its post-processing. Read from the resource of a world, not from a <see cref="WorldEnvironment"/> node.</summary>
    [ExportGroup("Canvas")]
    [Export]
    public CanvasProfile? Canvas { get; set; }

    /// <summary>World direction the wind blows towards (normalized when packed). Foliage, grass and water read it.</summary>
    [ExportGroup("Wind")]
    [Export]
    public Vector3 WindDirection { get; set; } = new(1f, 0f, 0.3f);

    /// <summary>Wind strength (0 = calm, 1 = a steady breeze).</summary>
    [Export(Range = "0,4,0.01")]
    public float WindStrength { get; set; }

    /// <summary>Main sway frequency in Hz.</summary>
    [Export(Range = "0,4,0.01")]
    public float WindFrequency { get; set; } = 0.5f;

    /// <summary>How much gusts vary across space and time (0..1).</summary>
    [Export(Range = "0,1,0.01")]
    public float WindTurbulence { get; set; } = 0.4f;

    /// <summary>
    /// Gusts on the simple wind (G8e.5, ADR 0278; 0..1, 0 = none): grass and foliage without branch pivots sway with the
    /// same slow gust field that rolls through hierarchical trees, their strength varying by ± this fraction across the
    /// world and over time. Trees with pivots always gust (± 40 %).
    /// </summary>
    [Export(Range = "0,1,0.01")]
    public float WindGusts { get; set; }

    /// <summary>Distance and height fog over every lit surface (Godot's <c>fog_enabled</c>).</summary>
    [ExportGroup("Fog")]
    [Export]
    public bool FogEnabled { get; set; }

    /// <summary>Fog colour where it is not lit by the sun, authored in sRGB (Godot's <c>fog_light_color</c>).</summary>
    [Export]
    public Vector3 FogLightColor { get; set; } = new(0.52f, 0.60f, 0.68f);

    /// <summary>Fog density per metre (Godot's <c>fog_density</c>).</summary>
    [Export(Range = "0,1,0.0001")]
    public float FogDensity { get; set; } = 0.01f;

    /// <summary>World height where height fog starts thinning (Godot's <c>fog_height</c>).</summary>
    [Export(Range = "-1024,1024,0.1")]
    public float FogHeight { get; set; }

    /// <summary>How fast fog thins above <see cref="FogHeight"/>, per metre (Godot's <c>fog_height_density</c>); 0 = uniform fog.</summary>
    [Export(Range = "0,4,0.001")]
    public float FogHeightDensity { get; set; }

    /// <summary>How much the sun colours fog looking towards it (Godot's <c>fog_sun_scatter</c>).</summary>
    [Export(Range = "0,1,0.01")]
    public float FogSunScatter { get; set; }

    /// <summary>
    /// How far the fog's colour follows the sky (Godot's <c>fog_aerial_perspective</c>): 0 is <see cref="FogLightColor"/>,
    /// 1 the sky just above the horizon in the view direction (from the sky's baked radiance), so the fog matches the sky
    /// at every hour. Active only with a <see cref="Sky"/>, <see cref="ReflectedLightSource"/> not
    /// <see cref="MainframeEngine.ReflectedLightSource.Disabled"/> and the radiance baked; otherwise (and on
    /// <see cref="Label3D"/> text) the fog silently keeps <see cref="FogLightColor"/>.
    /// </summary>
    [Export(Range = "0,1,0.01")]
    public float FogAerialPerspective { get; set; }

    /// <summary>
    /// Fog lit by the sun through its shadow maps, so light shafts fall through gaps in any view (Godot's
    /// <c>volumetric_fog_enabled</c>; ADR 0171): a half-resolution ray march over <see cref="VolumetricFogLength"/> as a
    /// post effect of the main view (and of a post-processed <see cref="SubViewport"/>). Its density follows the height fog's
    /// shape (<see cref="FogHeight"/>, <see cref="FogHeightDensity"/>); beyond the length the analytic fog takes over.
    /// </summary>
    [ExportGroup("Volumetric Fog")]
    [Export]
    public bool VolumetricFogEnabled { get; set; }

    /// <summary>Extinction per metre at and below <see cref="FogHeight"/> (Godot's <c>volumetric_fog_density</c>).</summary>
    [Export(Range = "0,1,0.0001")]
    public float VolumetricFogDensity { get; set; } = 0.05f;

    /// <summary>The colour the fog scatters light with, authored in sRGB (Godot's <c>volumetric_fog_albedo</c>).</summary>
    [Export]
    public Vector3 VolumetricFogAlbedo { get; set; } = Vector3.One;

    /// <summary>Light the fog emits itself, authored in sRGB (Godot's <c>volumetric_fog_emission</c>); black = none.</summary>
    [Export]
    public Vector3 VolumetricFogEmission { get; set; }

    /// <summary>Scales <see cref="VolumetricFogEmission"/> (Godot's <c>volumetric_fog_emission_energy</c>).</summary>
    [Export(Range = "0,1024,0.01")]
    public float VolumetricFogEmissionEnergy { get; set; } = 1f;

    /// <summary>
    /// Henyey–Greenstein anisotropy (Godot's <c>volumetric_fog_anisotropy</c>): positive scatters forwards, so the fog
    /// glows towards the sun; 0 is isotropic.
    /// </summary>
    [Export(Range = "-0.9,0.9,0.01")]
    public float VolumetricFogAnisotropy { get; set; } = 0.2f;

    /// <summary>How far from the camera the march reaches, in metres (Godot's <c>volumetric_fog_length</c>).</summary>
    [Export(Range = "0,1024,0.01")]
    public float VolumetricFogLength { get; set; } = 64f;

    /// <summary>
    /// The march starts where its ray drops below <see cref="VolumetricFogStartHeight"/> (#310, an engine addition) and
    /// covers <see cref="VolumetricFogLength"/> from there, so a camera high above the fog spends its steps on the layer
    /// near the ground, not on the empty air above it. Off: the march starts at the camera. The analytic fog counts the
    /// air above the start height; put it where the height fog is already thin.
    /// </summary>
    [Export]
    public bool VolumetricFogStartHeightEnabled { get; set; }

    /// <summary>The world height the march starts below while <see cref="VolumetricFogStartHeightEnabled"/> (m).</summary>
    [Export(Range = "-1024,8192,0.1")]
    public float VolumetricFogStartHeight { get; set; } = 100f;

    /// <summary>
    /// How the march's steps crowd towards the camera (Godot's <c>volumetric_fog_detail_spread</c>): step i of n ends at
    /// (i / n)^spread of the ray; 1 = even steps.
    /// </summary>
    [Export(Range = "0.5,6,0.01")]
    public float VolumetricFogDetailSpread { get; set; } = 2f;

    /// <summary>How much the sky's ambient light lights the fog (Godot's <c>volumetric_fog_ambient_inject</c>); 0 = only the sun.</summary>
    [Export(Range = "0,16,0.01")]
    public float VolumetricFogAmbientInject { get; set; }

    /// <summary>
    /// How much of the analytic fog's own light the march keeps over its stretch (#486, an engine addition): per step, the
    /// colour the analytic fog has in that direction (<see cref="FogLightColor"/> with <see cref="FogAerialPerspective"/>,
    /// without <see cref="FogSunScatter"/>) × this, with the sun's shadowed light on top. At 1 the haze without the sun
    /// (dusk, night) is as bright with the march as with the analytic fog alone; 0 (default) = only the sun and
    /// <see cref="VolumetricFogAmbientInject"/> light it. Needs <see cref="FogEnabled"/>.
    /// </summary>
    [Export(Range = "0,1,0.01")]
    public float VolumetricFogAnalyticLight { get; set; }

    /// <summary>How much the fog covers the sky (Godot's <c>volumetric_fog_sky_affect</c>): 1 fully, 0 not at all.</summary>
    [Export(Range = "0,1,0.01")]
    public float VolumetricFogSkyAffect { get; set; } = 1f;

    /// <summary>
    /// Blends each frame's march with the previous frames' (Godot's <c>volumetric_fog_temporal_reprojection_enabled</c>):
    /// smooth shafts from 24 steps; off shows the march's dither.
    /// </summary>
    [Export]
    public bool VolumetricFogTemporalReprojectionEnabled { get; set; } = true;

    /// <summary>The history's weight (Godot's <c>volumetric_fog_temporal_reprojection_amount</c>): higher is smoother and slower.</summary>
    [Export(Range = "0.5,0.99,0.001")]
    public float VolumetricFogTemporalReprojectionAmount { get; set; } = 0.9f;

    /// <summary>The size of the density noise's features in metres (an engine addition; the noise drifts with the wind).</summary>
    [Export(Range = "0.5,256,0.1")]
    public float VolumetricFogNoiseScale { get; set; } = 8f;

    /// <summary>How much the noise varies the density (0 = uniform, 1 = from none to twice the density).</summary>
    [Export(Range = "0,1,0.01")]
    public float VolumetricFogNoiseStrength { get; set; }

    /// <summary>
    /// Drifts the sky's clouds (ADR 0297): <see cref="Sky.CloudOffset"/> += the wind's XZ direction ×
    /// <see cref="Sky.CloudWindSpeed"/> × <paramref name="delta"/> seconds, wrapped to the field's period. A vertical or zero
    /// wind direction does not drift.
    /// </summary>
    internal void Advance(float delta)
    {
        if (Sky is not { CloudsActive: true } sky || sky.CloudWindSpeed == 0f)
            return;
        var xz = new Vector2(WindDirection.X, WindDirection.Z);
        if (xz.LengthSquared() < 1e-8f)
            return;
        var step = Vector2.Normalize(xz) * (sky.CloudWindSpeed * delta);
        sky.CloudOffset = CloudField.WrapOffset(sky.CloudOffset + step, sky.CloudScale);
    }

    /// <summary>The wind and fog packed for the per-frame shader data (linear colour, normalized direction).</summary>
    public FrameEnvironment FrameEnvironment => GetFrameEnvironment(volumetricFog: false);

    /// <summary>
    /// <see cref="FrameEnvironment"/>; with <paramref name="volumetricFog"/> (the view runs the volumetric fog, ADR 0171)
    /// the analytic fog starts at <see cref="VolumetricFogLength"/> (fog colour alpha = 1 + the start distance), so the
    /// two never count the same air twice; with a start height (#310) <see cref="FrameEnvironment.FogStartHeight"/> moves
    /// that start per pixel to where the ray enters the march's volume.
    /// </summary>
    /// <param name="volumetricFog">The view runs the volumetric fog: the analytic fog starts where it ends.</param>
    /// <param name="volumetricClouds">The view runs the Volumetric cloud tier (ADR 0297): the cloud rows say so
    /// (<c>cloudSun.w</c> = 1) and the sky skips its Layer tier.</param>
    public FrameEnvironment GetFrameEnvironment(bool volumetricFog, bool volumetricClouds = false)
    {
        var clouds = CloudFrameData;
        if (volumetricClouds && clouds.Active)
            clouds = clouds with { Sun = clouds.Sun with { W = 1f } };
        var dir = WindDirection.LengthSquared() > 1e-8f ? Vector3.Normalize(WindDirection) : Vector3.UnitX;
        var fog = ColorSpace.SrgbToLinear(FogLightColor);
        var volumetric = VolumetricFogSettings;
        var running = volumetricFog && volumetric.Active;
        var start = running ? volumetric.Length : 0f;
        return new FrameEnvironment(
            new Vector4(dir, WindStrength),
            new Vector4(WindFrequency, WindTurbulence, 24f, Math.Clamp(WindGusts, 0f, 1f)),
            new Vector4(fog, FogEnabled ? 1f + start : 0f),
            new Vector4(FogDensity, FogHeight, FogHeightDensity, FogSunScatter),
            Math.Clamp(FogAerialPerspective, 0f, 1f),
            clouds,
            running ? volumetric.PackedStartHeight : float.MaxValue);
    }

    /// <summary>
    /// The Volumetric cloud tier for <paramref name="quality"/> (ADR 0297): active while the sky's clouds are and the tier
    /// is <see cref="CloudQuality.Volumetric"/>. A struct, no allocation.
    /// </summary>
    internal VolumetricCloudSettings VolumetricCloudSettings(CloudQuality quality) =>
        quality == CloudQuality.Volumetric && Sky is { CloudsActive: true } sky
            ? new VolumetricCloudSettings(true, sky.PhysicalSettings.ToAtmosphere().BottomRadius * 1000f)
            : default;

    /// <summary>
    /// The sky's clouds as the frame data's cloud rows (ADR 0297): zero without them (no sky, another sky type, disabled,
    /// no coverage). The sun is the physical sky's (<see cref="ResolvePhysicalSun"/>) through the atmosphere to the
    /// layer's middle; the moon is <see cref="Sky.CloudMoonIlluminance"/> towards <see cref="Sky.MoonDirection"/>.
    /// </summary>
    public CloudFrameData CloudFrameData
    {
        get
        {
            if (Sky is not { CloudsActive: true } sky)
                return default;
            var thickness = MathF.Max(sky.CloudThickness, 1f);
            var scale = MathF.Max(sky.CloudScale, 1f);
            var offset = CloudField.WrapOffset(sky.CloudOffset, scale);
            ResolvePhysicalSun(sky, out var sunDirection, out var sunColor, out var sunIntensity);
            var sun = sunDirection.LengthSquared() > 1e-12f ? Vector3.Normalize(sunDirection) : Vector3.UnitY;
            var physical = sky.PhysicalSettings;
            var illuminance = ColorSpace.SrgbToLinear(sunColor) * (sunIntensity * physical.EnergyMultiplier);
            var transmittance = sun.Y < 0f ? Vector3.Zero
                : AtmosphereModel.SunTransmittance(physical.ToAtmosphere(),
                    physical.AltitudeMeters + sky.CloudBaseHeight + 0.5f * thickness, sun);
            var moon = sky.MoonDirection.LengthSquared() > 1e-12f ? Vector3.Normalize(sky.MoonDirection) : Vector3.UnitY;
            return new CloudFrameData(
                new Vector4(sky.CloudBaseHeight, thickness, Math.Clamp(sky.CloudCoverage, 0f, 1f), sky.CloudDensity),
                new Vector4(offset, 1f / scale, Math.Clamp(sky.CloudShadowStrength, 0f, 1f)),
                new Vector4(illuminance * transmittance, 0f),
                new Vector4(sun, 0f),
                new Vector4(Vector3.Max(sky.CloudMoonIlluminance, Vector3.Zero), 0f),
                new Vector4(moon, 0f));
        }
    }

    /// <summary>The volumetric fog packed for its post effect (linear colours; ADR 0171). A struct, no allocation.</summary>
    internal VolumetricFogSettings VolumetricFogSettings => new(
        VolumetricFogEnabled,
        MathF.Max(VolumetricFogDensity, 0f),
        ColorSpace.SrgbToLinear(VolumetricFogAlbedo),
        ColorSpace.SrgbToLinear(VolumetricFogEmission) * MathF.Max(VolumetricFogEmissionEnergy, 0f),
        Math.Clamp(VolumetricFogAnisotropy, -0.95f, 0.95f),
        MathF.Max(VolumetricFogLength, 0f),
        Math.Clamp(VolumetricFogDetailSpread, 0.5f, 6f),
        MathF.Max(VolumetricFogAmbientInject, 0f),
        Math.Clamp(VolumetricFogSkyAffect, 0f, 1f),
        VolumetricFogTemporalReprojectionEnabled,
        Math.Clamp(VolumetricFogTemporalReprojectionAmount, 0f, 0.99f),
        MathF.Max(VolumetricFogNoiseScale, 0.01f),
        Math.Clamp(VolumetricFogNoiseStrength, 0f, 1f),
        FogHeight,
        MathF.Max(FogHeightDensity, 0f))
    {
        StartHeight = VolumetricFogStartHeightEnabled ? VolumetricFogStartHeight : null,
        AnalyticLight = FogEnabled ? Math.Clamp(VolumetricFogAnalyticLight, 0f, 1f) : 0f,
    };

    /// <summary>
    /// The packed post-processing settings this environment asks the renderer for (ADR 0124, ADR 0165, ADR 0168, ADR 0169):
    /// <see cref="PostProcess"/>'s, or the engine defaults without a profile, with <see cref="CameraAttributes"/>' depth of
    /// field and film effects. A struct copy (no allocation); the tree's root world's is used by the main view, a
    /// post-processed <see cref="SubViewport"/>'s world's by that view.
    /// </summary>
    public PostProcessSettings PostProcessSettings
    {
        get
        {
            var settings = PostProcess?.Settings ?? PostProcessSettings.Default;
            return CameraAttributes is { } attributes ? attributes.ApplyTo(settings) : settings;
        }
    }

    /// <summary>
    /// The sky's offscreen work for this frame (the physical sky's LUTs; ADR 0154), recorded by the render server with no
    /// render pass active before anything draws the sky.
    /// </summary>
    internal void PrepareSky(RenderServer server, Silk.NET.Vulkan.CommandBuffer cb)
    {
        if (Sky is { } sky)
            SyncSky(server, sky).Prepare(cb);
    }

    /// <summary>The sky environment built for <see cref="Sky"/> (null before the first frame draws it; tests).</summary>
    internal SkyEnvironment? SkyEnvironment => _skyEnvironment;

    internal void DrawSky(RenderServer server, ICamera camera) => SyncSky(server)?.Draw(camera);

    /// <summary>Whether the sky lights the world: there is one, and ambient or reflected light comes from it.</summary>
    private bool UsesSkyLighting => Sky is not null &&
                                    (AmbientSource == AmbientSource.Sky || ReflectedLightSource != ReflectedLightSource.Disabled);

    /// <summary>
    /// Captures the sky into the image-based lighting cubes when it changed (<see cref="SkyRadiance.Update"/>). Called by
    /// the render server with the frame's command buffer and no render pass active, before the world's views draw.
    /// </summary>
    internal void UpdateSkyLighting(RenderServer server, Silk.NET.Vulkan.CommandBuffer cb)
    {
        if (!UsesSkyLighting || server.Vulkan is not { } vk || SyncSky(server) is not { CanDraw: true } env)
            return;
        var size = Sky!.RadianceSizePixels;
        if (_radiance is not null && _radiance.Size != size)
        {
            _radiance.Dispose(); // deletion-queued; the views rebind the new cubes (their id changes)
            _radiance = null;
        }

        _radiance ??= new SkyRadiance(vk, size);
        _radiance.Update(cb, env, Sky.ProcessMode, CloudFrameData);
    }

    /// <summary>The captured sky to bind for this world's views, or null (no sky lighting yet, or none wanted).</summary>
    internal EnvironmentMaps? SkyLightingMaps => UsesSkyLighting && _radiance is { IsBaked: true } radiance ? radiance.Maps : null;

    /// <summary>The image-based lighting cubes (null until the sky lights the world).</summary>
    internal SkyRadiance? Radiance => _radiance;

    /// <summary>
    /// The light-UBO environment flags for this world (<c>kEnv*</c> in <c>lights_data.slang</c>):
    /// <paramref name="maps"/> is what <see cref="SkyLightingMaps"/> returned.
    /// </summary>
    internal int EnvironmentFlags(EnvironmentMaps? maps)
    {
        var flags = 0;
        if (ReflectedLightSource == ReflectedLightSource.Disabled)
            flags |= LightEnvironment.EnvironmentNoSpecular;
        else if (maps is not null)
            flags |= LightEnvironment.EnvironmentSkySpecular;
        if (maps is not null && AmbientSource == AmbientSource.Sky)
            flags |= LightEnvironment.EnvironmentSkyDiffuse;
        return flags;
    }

    // Builds or rebuilds the sky's GPU objects and copies the resource's parameters into them; null without a sky.
    private SkyEnvironment? SyncSky(RenderServer server) => Sky is { } sky ? SyncSky(server, sky) : null;

    // Builds the sky environment when the mode or images changed and copies the parameters into it.
    private SkyEnvironment SyncSky(RenderServer server, Sky sky)
    {
        if (_skyEnvironment is null
            || _builtMode != sky.Mode
            || !string.Equals(_builtPanorama, sky.Panorama, StringComparison.Ordinal)
            || !ReferenceEquals(_builtFaces, sky.CubemapFaces))
            BuildSky(server, sky);

        var env = _skyEnvironment!;
        env.SkyColor = sky.SkyColor;
        env.HorizonColor = sky.HorizonColor;
        env.GroundColor = sky.GroundColor;
        env.SunDirection = sky.SunDirection;
        env.SunColor = sky.SunColor;
        env.SunIntensity = sky.SunIntensity;
        env.SunAngularRadius = sky.SunAngularRadius;
        env.HorizonSharpness = sky.HorizonSharpness;
        env.CustomFov = sky.CustomFov;
        if (sky.Mode == SkyEnvironmentType.Physical)
            SyncPhysicalSun(env, sky);
        return env;
    }

    // The physical sky's sun is the world's first DirectionalLight3D (Godot's rule for sky shaders): towards its +Z axis,
    // with its colour and energy as the sun's illuminance. Without one, Sky.SunDirection and Sky.SunColor at energy 1.
    private void SyncPhysicalSun(SkyEnvironment env, Sky sky)
    {
        env.Physical = sky.PhysicalSettings;
        env.NightSkyColor = sky.NightSkyColor;
        env.NightSkyEnergy = sky.NightSkyEnergy;
        env.StarsEnergy = sky.StarsEnergy;
        env.MoonAngularRadius = sky.MoonAngularRadius;
        env.MoonDirection = sky.MoonDirection;
        env.MoonColor = sky.MoonColor;
        env.StarsRotation = sky.StarsRotation;
        env.NightFactor = sky.NightFactor;
        ResolvePhysicalSun(sky, out var direction, out var color, out var intensity);
        env.SunDirection = direction;
        env.SunColor = color;
        env.SunIntensity = intensity;
    }

    // A DirectionalLight's SkyIlluminance, when set, replaces its Color and Intensity here (the sky then does not
    // attenuate a sun the caller already coloured with the atmosphere's transmittance).
    internal void ResolvePhysicalSun(Sky sky, out Vector3 direction, out Vector3 color, out float intensity)
    {
        direction = sky.SunDirection;
        color = sky.SunColor;
        intensity = 1f;
        if (World?.Lights.DirectionalLights is not [var light, ..])
            return;
        direction = -light.Direction;
        if (light is DirectionalLight { SkyIlluminance: { } s })
        {
            color = new Vector3(s.X, s.Y, s.Z);
            intensity = s.W;
        }
        else
        {
            color = light.Color;
            intensity = light.Intensity;
        }
    }

    private void BuildSky(RenderServer server, Sky sky)
    {
        ReleaseSky();
        _skyEnvironment = sky.Mode switch
        {
            SkyEnvironmentType.Panoramic => new SkyPanoramic(server.Renderer, sky.Panorama),
            SkyEnvironmentType.Cubemap => new SkyCubemap(server.Renderer,
                sky.CubemapFaces ?? throw new InvalidOperationException("A cubemap sky needs 6 CubemapFaces.")),
            SkyEnvironmentType.Physical => new SkyPhysical(server.Renderer),
            _ => new SkyProcedural(server.Renderer),
        };
        _builtMode = sky.Mode;
        _builtPanorama = sky.Panorama;
        _builtFaces = sky.CubemapFaces;
        _server = server;
        server.Track(this);
    }

    internal void ReleaseSky()
    {
        _radiance?.Dispose();
        _radiance = null;
        _skyEnvironment?.Dispose();
        _skyEnvironment = null;
        _server?.Untrack(this);
        _server = null;
    }

    void IRenderResourceOwner.ReleaseRenderResourcesForShutdown() => ReleaseSky();
}

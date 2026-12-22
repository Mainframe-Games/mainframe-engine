using System.Numerics;

namespace MainframeEngine;

/// <summary>Where ambient light comes from (Godot's <c>Environment.AmbientSource</c>, the two sources the engine has).</summary>
public enum AmbientSource : byte
{
    /// <summary><see cref="WorldEnvironment.AmbientColor"/> everywhere.</summary>
    Color,

    /// <summary>The sky's irradiance (image-based lighting, ADR 0150); the colour while there is no sky.</summary>
    Sky,
}

/// <summary>Where reflections come from (Godot's <c>Environment.ReflectionSource</c>).</summary>
public enum ReflectedLightSource : byte
{
    /// <summary>The sky when the world has one, else a uniform environment of the ambient colour.</summary>
    Background,

    /// <summary>No reflected light.</summary>
    Disabled,

    /// <summary>The sky (the ambient colour while there is no sky).</summary>
    Sky,
}

/// <summary>
/// Sky, ambient and reflected light, wind and fog for its viewport's world, and the post-processing look it asks the
/// renderer for (Godot's <c>WorldEnvironment</c>). The sky is described by a <see cref="MainframeEngine.Sky"/> resource;
/// the render server builds the matching <see cref="SkyEnvironment"/> on first use and rebuilds it when the sky's mode or
/// images change. A physical sky's sun is the world's first <see cref="DirectionalLight3D"/> (ADR 0154). Only the first
/// environment in a world is used. With a sky, PBR materials reflect it and <see cref="AmbientSource"/> can light the world
/// with it: the render server captures it into image-based lighting cubes (<see cref="SkyRadiance"/>, ADR 0150) when it
/// changes. Tonemap, auto exposure, glow, light shafts, SSAO and the colour adjustments live in a
/// <see cref="PostProcessProfile"/> (<see cref="PostProcess"/>, ADR 0169), the lens in <see cref="CameraAttributes"/>.
/// </summary>
[EditorIcon("world", Family = EditorIconFamily.Space3D)]
[SerializedVersion(2)]
public class WorldEnvironment : Node, IRenderResourceOwner
{
    private World3D? _world;
    private Vector3 _ambientColor = LightEnvironment.DefaultAmbientColor;
    private SkyEnvironment? _skyEnvironment;
    private RenderServer? _server;
    private SkyEnvironmentType _builtMode;
    private string? _builtPanorama;
    private string[]? _builtFaces;
    private SkyRadiance? _radiance;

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
            if (_world is not null && ReferenceEquals(_world.Environment, this))
                _world.Lights.AmbientColor = value;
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
    /// Scenes written before ADR 0169 (version 1) kept the post-processing settings on the environment itself: they load
    /// into an inline <see cref="PostProcessProfile"/> on <see cref="PostProcess"/>, which the next save writes as a
    /// sub-resource.
    /// </summary>
    [SerializedMigration(1)]
    internal static void MovePostProcessIntoProfile(Serialization.PropertyBag properties)
    {
        Serialization.PropertyBag? moved = null;
        foreach (var name in PostProcessProfile.MovedPropertyNames)
        {
            if (!properties.TryGet(name, out var value))
                continue;
            (moved ??= new Serialization.PropertyBag()).Set(name, value);
            properties.Remove(name);
        }

        if (moved is not null && !properties.Contains(nameof(PostProcess)))
            properties.SetInlineResource(nameof(PostProcess), nameof(PostProcessProfile), moved);
    }

    protected override void OnEnterTree()
    {
        base.OnEnterTree();
        _world = GetWorld3D();
        _world?.AddEnvironment(this);
    }

    /// <summary>
    /// Drifts the sky's clouds (ADR 0297): <see cref="Sky.CloudOffset"/> += the wind's XZ direction ×
    /// <see cref="Sky.CloudWindSpeed"/> × the frame's (scaled) delta, wrapped to the field's period. A vertical or zero
    /// wind direction does not drift.
    /// </summary>
    protected override void OnProcess(in GameTime gameTime)
    {
        base.OnProcess(gameTime);
        if (Sky is not { CloudsActive: true } sky || sky.CloudWindSpeed == 0f)
            return;
        var xz = new Vector2(WindDirection.X, WindDirection.Z);
        if (xz.LengthSquared() < 1e-8f)
            return;
        var step = Vector2.Normalize(xz) * (sky.CloudWindSpeed * gameTime.DeltaTime);
        sky.CloudOffset = CloudField.WrapOffset(sky.CloudOffset + step, sky.CloudScale);
    }

    protected override void OnExitTree()
    {
        _world?.RemoveEnvironment(this);
        _world = null;
        base.OnExitTree();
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
        if (_world?.Lights.DirectionalLights is not [var light, ..])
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

    private void ReleaseSky()
    {
        _radiance?.Dispose();
        _radiance = null;
        _skyEnvironment?.Dispose();
        _skyEnvironment = null;
        _server?.Untrack(this);
        _server = null;
    }

    void IRenderResourceOwner.ReleaseRenderResourcesForShutdown() => ReleaseSky();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            ReleaseSky();
        base.Dispose(disposing);
    }
}

/// <summary>Pixels across a face of a sky's lighting cube (<see cref="Sky.RadianceSize"/>, Godot's <c>radiance_size</c>).</summary>
public enum SkyRadianceSize : byte
{
    Size32,
    Size64,
    Size128,
    Size256,
    Size512,
    Size1024,
}

/// <summary>How a sky's lighting follows its changes (<see cref="Sky.ProcessMode"/>, Godot's <c>process_mode</c>).</summary>
public enum SkyProcessMode : byte
{
    /// <summary>A changing sky re-bakes at most every <see cref="SkyRadiance.MinFramesBetweenBakes"/> frames (a static one once).</summary>
    Automatic,

    /// <summary>A changing sky re-bakes every frame.</summary>
    RealTime,
}

/// <summary>
/// Sky settings for a <see cref="WorldEnvironment"/>: procedural gradient + sun, an equirectangular panorama,
/// or a cubemap (see <see cref="SkyEnvironment"/>). Defaults match <see cref="SkyEnvironment"/>'s.
/// </summary>
[EditorIcon("cloud")]
public class Sky : Resource
{
    [Export]
    public SkyEnvironmentType Mode { get; set; } = SkyEnvironmentType.Procedural;

    /// <summary>
    /// Pixels across a face of the sky's image-based lighting cube (Godot's <c>radiance_size</c>): larger keeps sharper
    /// mirror reflections and costs more per bake. Default <see cref="SkyRadianceSize.Size128"/> (Godot's is 256).
    /// </summary>
    [Export]
    public SkyRadianceSize RadianceSize { get; set; } = SkyRadianceSize.Size128;

    /// <summary>
    /// How the sky's lighting follows changes (Godot's <c>process_mode</c>): <see cref="SkyProcessMode.Automatic"/>
    /// re-bakes a changing sky at most every few frames; <see cref="SkyProcessMode.RealTime"/> every frame it changes
    /// (a fast day-night cycle; use a small <see cref="RadianceSize"/>).
    /// </summary>
    [Export]
    public SkyProcessMode ProcessMode { get; set; } = SkyProcessMode.Automatic;

    /// <summary><see cref="RadianceSize"/> in pixels.</summary>
    public uint RadianceSizePixels => RadianceSize switch
    {
        SkyRadianceSize.Size32 => 32,
        SkyRadianceSize.Size64 => 64,
        SkyRadianceSize.Size256 => 256,
        SkyRadianceSize.Size512 => 512,
        SkyRadianceSize.Size1024 => 1024,
        _ => SkyRadiance.DefaultSize,
    };

    /// <summary>Equirectangular image for <see cref="SkyEnvironmentType.Panoramic"/>.</summary>
    [Export(File = "*.png,*.jpg,*.jpeg,*.hdr")]
    public string? Panorama { get; set; }

    /// <summary>Six images (+X, -X, +Y, -Y, +Z, -Z) for <see cref="SkyEnvironmentType.Cubemap"/>.</summary>
    [Export(File = "*.png,*.jpg,*.jpeg")]
    public string[]? CubemapFaces { get; set; }

    /// <summary>
    /// Field of view the sky is drawn with, degrees (Godot's <c>Environment.sky_custom_fov</c>); 0 (default) uses the
    /// camera's. A narrow, almost orthographic camera with a wider value here shows more of the panorama instead of a
    /// magnified slice. Lighting from the sky is unaffected.
    /// </summary>
    [Export(Range = "0,180,0.1")]
    public float CustomFov { get; set; }

    [ExportGroup("Procedural")]
    [Export]
    public Vector3 SkyColor { get; set; } = new(0.18f, 0.48f, 0.87f);

    [Export]
    public Vector3 HorizonColor { get; set; } = new(0.70f, 0.85f, 1.00f);

    [Export]
    public Vector3 GroundColor { get; set; } = SkyEnvironment.DefaultGroundColor;

    [Export]
    public float HorizonSharpness { get; set; } = 6f;

    [ExportGroup("Sun")]
    [Export]
    public Vector3 SunDirection { get; set; } = Vector3.Normalize(new Vector3(0.3f, 1f, 0.5f));

    [Export]
    public Vector3 SunColor { get; set; } = new(1.00f, 0.95f, 0.85f);

    [Export(Range = "0,100,0.01")]
    public float SunIntensity { get; set; } = 20f;

    /// <summary>Angular radius of the sun disk in degrees.</summary>
    [Export(Range = "0,10,0.01")]
    public float SunAngularRadius { get; set; } = 0.53f;

    // Physical (ADR 0154): Godot's PhysicalSkyMaterial names; GroundColor (above) is the ground albedo.

    /// <summary>Rayleigh scattering strength (Godot's <c>rayleigh_coefficient</c>; 2 = Earth).</summary>
    [ExportGroup("Physical")]
    [Export(Range = "0,64,0.01")]
    public float RayleighCoefficient { get; set; } = PhysicalSkySettings.DefaultRayleighCoefficient;

    /// <summary>Tint of Rayleigh scattering (Godot's <c>rayleigh_color</c>).</summary>
    [Export]
    public Vector3 RayleighColor { get; set; } = PhysicalSkySettings.DefaultRayleighColor;

    /// <summary>Mie (haze) scattering strength (Godot's <c>mie_coefficient</c>; 0.005 = Earth).</summary>
    [Export(Range = "0,1,0.0001")]
    public float MieCoefficient { get; set; } = PhysicalSkySettings.DefaultMieCoefficient;

    /// <summary>How tightly haze glows around the sun, −1..1 (Godot's <c>mie_eccentricity</c>).</summary>
    [Export(Range = "-1,1,0.01")]
    public float MieEccentricity { get; set; } = 0.8f;

    /// <summary>Tint of Mie scattering (Godot's <c>mie_color</c>).</summary>
    [Export]
    public Vector3 MieColor { get; set; } = PhysicalSkySettings.DefaultMieColor;

    /// <summary>Haze density multiplier (Godot's <c>turbidity</c>; 10 = Earth).</summary>
    [Export(Range = "0,1000,0.01")]
    public float Turbidity { get; set; } = PhysicalSkySettings.DefaultTurbidity;

    /// <summary>Multiplies the sun disc's size (Godot's <c>sun_disk_scale</c>).</summary>
    [Export(Range = "0,360,0.01")]
    public float SunDiskScale { get; set; } = 1f;

    /// <summary>Multiplies the sky's and the sun disc's brightness (Godot's <c>energy_multiplier</c>).</summary>
    [Export(Range = "0,128,0.01")]
    public float EnergyMultiplier { get; set; } = 1f;

    /// <summary>The camera's height above sea level, in metres.</summary>
    [Export(Range = "0,20000,1")]
    public float AltitudeMeters { get; set; } = 300f;

    // Night (physical only): the glow, stars and moon disc. The cycle (DayNightCycle) sets the runtime-only ones.

    /// <summary>The night glow's colour (sRGB). It also lights the world through the sky's lighting capture.</summary>
    [ExportGroup("Night")]
    [Export]
    public Vector3 NightSkyColor { get; set; } = new(0.10f, 0.18f, 0.42f);

    /// <summary>The night glow's radiance; 0 (default) = off. Scaled by <see cref="NightFactor"/>.</summary>
    [Export(Range = "0,16,0.001")]
    public float NightSkyEnergy { get; set; }

    /// <summary>The stars' brightness; 0 (default) = off. Scaled by <see cref="NightFactor"/>; they fade in a bright sky.</summary>
    [Export(Range = "0,64,0.01")]
    public float StarsEnergy { get; set; }

    /// <summary>Angular radius of the moon disc in degrees (default 1.2, about 4.5 × the real moon's).</summary>
    [Export(Range = "0,10,0.01")]
    public float MoonAngularRadius { get; set; } = 1.2f;

    /// <summary>World direction towards the moon (runtime; set by <see cref="DayNightCycle"/>).</summary>
    public Vector3 MoonDirection { get; set; } = Vector3.UnitY;

    /// <summary>The moon disc's colour (sRGB, already scaled by its brightness; zero = no moon; runtime).</summary>
    public Vector3 MoonColor { get; set; }

    /// <summary>Rotates the star field into the world (runtime; the cycle turns it about the celestial pole).</summary>
    public Quaternion StarsRotation { get; set; } = Quaternion.Identity;

    /// <summary>0 by day, 1 (default) at night: scales the night glow and the stars (runtime; the cycle sets 1 − daylight).</summary>
    public float NightFactor { get; set; } = 1f;

    // Clouds (physical only, ADR 0297): one layer whose coverage a game animates; the tier is RenderServer.CloudQuality.

    /// <summary>
    /// Draws a cloud layer on the physical sky, shadows every directional light with it and puts it into the sky's
    /// lighting capture (ADR 0297). Off by default; ignored unless <see cref="Mode"/> is
    /// <see cref="SkyEnvironmentType.Physical"/>.
    /// </summary>
    [ExportGroup("Clouds")]
    [Export]
    public bool CloudsEnabled { get; set; }

    /// <summary>How much of the sky the layer covers: 0 clear, 1 a closed overcast. Animate it for weather.</summary>
    [Export(Range = "0,1,0.001")]
    public float CloudCoverage { get; set; } = 0.4f;

    /// <summary>Extinction per metre at full local density (1500 m at 0.02 is an optical depth of 30: thick clouds are opaque).</summary>
    [Export(Range = "0,0.2,0.0001")]
    public float CloudDensity { get; set; } = 0.02f;

    /// <summary>The world Y of the layer's bottom in metres (the scene's height, not <see cref="AltitudeMeters"/>).</summary>
    [Export(Range = "0,10000,1")]
    public float CloudBaseHeight { get; set; } = 1500f;

    /// <summary>The layer's depth in metres. The Layer tier draws a sheet at its middle.</summary>
    [Export(Range = "1,10000,1")]
    public float CloudThickness { get; set; } = 1500f;

    /// <summary>The size of the coverage noise's features in metres; the field repeats every 8 × this.</summary>
    [Export(Range = "100,50000,1")]
    public float CloudScale { get; set; } = 4000f;

    /// <summary>
    /// How fast the layer drifts, in metres per second, along <see cref="WorldEnvironment.WindDirection"/> projected onto
    /// XZ (<see cref="CloudOffset"/>).
    /// </summary>
    [Export(Range = "0,200,0.1")]
    public float CloudWindSpeed { get; set; } = 10f;

    /// <summary>How much the clouds shadow directional lights (0 = no shadows; the clouds still draw).</summary>
    [Export(Range = "0,1,0.01")]
    public float CloudShadowStrength { get; set; } = 1f;

    /// <summary>
    /// The layer's drift so far (world XZ, metres; runtime). The <see cref="WorldEnvironment"/> adds the wind every
    /// processed frame, so it pauses with the tree and follows the time scale; tests and cutscenes set it.
    /// </summary>
    public Vector2 CloudOffset { get; set; }

    /// <summary>
    /// The moon's illuminance on the clouds (linear; runtime): <see cref="DayNightCycle"/> sets its moon light's colour ×
    /// energy. Zero (default): the clouds are lit by the sun and the sky alone.
    /// </summary>
    public Vector3 CloudMoonIlluminance { get; set; }

    /// <summary>Whether the clouds draw: enabled on a physical sky with some coverage and density.</summary>
    public bool CloudsActive => CloudsEnabled && Mode == SkyEnvironmentType.Physical && CloudCoverage > 0f && CloudDensity > 0f;

    /// <summary>The physical-mode properties as the renderer's settings.</summary>
    public PhysicalSkySettings PhysicalSettings => new()
    {
        RayleighCoefficient = RayleighCoefficient,
        RayleighColor = RayleighColor,
        MieCoefficient = MieCoefficient,
        MieEccentricity = MieEccentricity,
        MieColor = MieColor,
        Turbidity = Turbidity,
        SunDiskScale = SunDiskScale,
        GroundColor = GroundColor,
        EnergyMultiplier = EnergyMultiplier,
        AltitudeMeters = AltitudeMeters,
    };
}

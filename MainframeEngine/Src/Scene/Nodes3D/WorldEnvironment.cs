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
/// renderer for (Godot's <c>WorldEnvironment</c>): a <see cref="SceneEnvironment"/> (<see cref="Settings"/>) in the tree, whose
/// properties are the node's. Only the first environment in a world is used. Tonemap, auto exposure, glow, light shafts, SSAO and the
/// colour adjustments live in a <see cref="PostProcessProfile"/> (<see cref="PostProcess"/>, ADR 0169), the lens in
/// <see cref="CameraAttributes"/>.
/// </summary>
[EditorIcon("world", Family = EditorIconFamily.Space3D)]
[SerializedVersion(2)]
public class WorldEnvironment : Node
{
    private World3D? _world;

    /// <summary>The settings, which the renderer reads.</summary>
    public SceneEnvironment Settings { get; } = new();

    /// <inheritdoc cref="SceneEnvironment.Sky"/>
    [Export]
    public Sky? Sky
    {
        get => Settings.Sky;
        set => Settings.Sky = value;
    }

    /// <inheritdoc cref="SceneEnvironment.AmbientColor"/>
    [Export]
    public Vector3 AmbientColor
    {
        get => Settings.AmbientColor;
        set => Settings.AmbientColor = value;
    }

    /// <inheritdoc cref="SceneEnvironment.AmbientSource"/>
    [Export]
    public AmbientSource AmbientSource
    {
        get => Settings.AmbientSource;
        set => Settings.AmbientSource = value;
    }

    /// <inheritdoc cref="SceneEnvironment.AmbientEnergy"/>
    [Export(Range = "0,16,0.01")]
    public float AmbientEnergy
    {
        get => Settings.AmbientEnergy;
        set => Settings.AmbientEnergy = value;
    }

    /// <inheritdoc cref="SceneEnvironment.ReflectedLightSource"/>
    [Export]
    public ReflectedLightSource ReflectedLightSource
    {
        get => Settings.ReflectedLightSource;
        set => Settings.ReflectedLightSource = value;
    }

    /// <inheritdoc cref="SceneEnvironment.PostProcess"/>
    [ExportGroup("Post-Processing")]
    [Export]
    public PostProcessProfile? PostProcess
    {
        get => Settings.PostProcess;
        set => Settings.PostProcess = value;
    }

    /// <inheritdoc cref="SceneEnvironment.CameraAttributes"/>
    [Export]
    public CameraAttributesPractical? CameraAttributes
    {
        get => Settings.CameraAttributes;
        set => Settings.CameraAttributes = value;
    }

    /// <inheritdoc cref="SceneEnvironment.WindDirection"/>
    [ExportGroup("Wind")]
    [Export]
    public Vector3 WindDirection
    {
        get => Settings.WindDirection;
        set => Settings.WindDirection = value;
    }

    /// <inheritdoc cref="SceneEnvironment.WindStrength"/>
    [Export(Range = "0,4,0.01")]
    public float WindStrength
    {
        get => Settings.WindStrength;
        set => Settings.WindStrength = value;
    }

    /// <inheritdoc cref="SceneEnvironment.WindFrequency"/>
    [Export(Range = "0,4,0.01")]
    public float WindFrequency
    {
        get => Settings.WindFrequency;
        set => Settings.WindFrequency = value;
    }

    /// <inheritdoc cref="SceneEnvironment.WindTurbulence"/>
    [Export(Range = "0,1,0.01")]
    public float WindTurbulence
    {
        get => Settings.WindTurbulence;
        set => Settings.WindTurbulence = value;
    }

    /// <inheritdoc cref="SceneEnvironment.WindGusts"/>
    [Export(Range = "0,1,0.01")]
    public float WindGusts
    {
        get => Settings.WindGusts;
        set => Settings.WindGusts = value;
    }

    /// <inheritdoc cref="SceneEnvironment.FogEnabled"/>
    [ExportGroup("Fog")]
    [Export]
    public bool FogEnabled
    {
        get => Settings.FogEnabled;
        set => Settings.FogEnabled = value;
    }

    /// <inheritdoc cref="SceneEnvironment.FogLightColor"/>
    [Export]
    public Vector3 FogLightColor
    {
        get => Settings.FogLightColor;
        set => Settings.FogLightColor = value;
    }

    /// <inheritdoc cref="SceneEnvironment.FogDensity"/>
    [Export(Range = "0,1,0.0001")]
    public float FogDensity
    {
        get => Settings.FogDensity;
        set => Settings.FogDensity = value;
    }

    /// <inheritdoc cref="SceneEnvironment.FogHeight"/>
    [Export(Range = "-1024,1024,0.1")]
    public float FogHeight
    {
        get => Settings.FogHeight;
        set => Settings.FogHeight = value;
    }

    /// <inheritdoc cref="SceneEnvironment.FogHeightDensity"/>
    [Export(Range = "0,4,0.001")]
    public float FogHeightDensity
    {
        get => Settings.FogHeightDensity;
        set => Settings.FogHeightDensity = value;
    }

    /// <inheritdoc cref="SceneEnvironment.FogSunScatter"/>
    [Export(Range = "0,1,0.01")]
    public float FogSunScatter
    {
        get => Settings.FogSunScatter;
        set => Settings.FogSunScatter = value;
    }

    /// <inheritdoc cref="SceneEnvironment.FogAerialPerspective"/>
    [Export(Range = "0,1,0.01")]
    public float FogAerialPerspective
    {
        get => Settings.FogAerialPerspective;
        set => Settings.FogAerialPerspective = value;
    }

    /// <inheritdoc cref="SceneEnvironment.VolumetricFogEnabled"/>
    [ExportGroup("Volumetric Fog")]
    [Export]
    public bool VolumetricFogEnabled
    {
        get => Settings.VolumetricFogEnabled;
        set => Settings.VolumetricFogEnabled = value;
    }

    /// <inheritdoc cref="SceneEnvironment.VolumetricFogDensity"/>
    [Export(Range = "0,1,0.0001")]
    public float VolumetricFogDensity
    {
        get => Settings.VolumetricFogDensity;
        set => Settings.VolumetricFogDensity = value;
    }

    /// <inheritdoc cref="SceneEnvironment.VolumetricFogAlbedo"/>
    [Export]
    public Vector3 VolumetricFogAlbedo
    {
        get => Settings.VolumetricFogAlbedo;
        set => Settings.VolumetricFogAlbedo = value;
    }

    /// <inheritdoc cref="SceneEnvironment.VolumetricFogEmission"/>
    [Export]
    public Vector3 VolumetricFogEmission
    {
        get => Settings.VolumetricFogEmission;
        set => Settings.VolumetricFogEmission = value;
    }

    /// <inheritdoc cref="SceneEnvironment.VolumetricFogEmissionEnergy"/>
    [Export(Range = "0,1024,0.01")]
    public float VolumetricFogEmissionEnergy
    {
        get => Settings.VolumetricFogEmissionEnergy;
        set => Settings.VolumetricFogEmissionEnergy = value;
    }

    /// <inheritdoc cref="SceneEnvironment.VolumetricFogAnisotropy"/>
    [Export(Range = "-0.9,0.9,0.01")]
    public float VolumetricFogAnisotropy
    {
        get => Settings.VolumetricFogAnisotropy;
        set => Settings.VolumetricFogAnisotropy = value;
    }

    /// <inheritdoc cref="SceneEnvironment.VolumetricFogLength"/>
    [Export(Range = "0,1024,0.01")]
    public float VolumetricFogLength
    {
        get => Settings.VolumetricFogLength;
        set => Settings.VolumetricFogLength = value;
    }

    /// <inheritdoc cref="SceneEnvironment.VolumetricFogStartHeightEnabled"/>
    [Export]
    public bool VolumetricFogStartHeightEnabled
    {
        get => Settings.VolumetricFogStartHeightEnabled;
        set => Settings.VolumetricFogStartHeightEnabled = value;
    }

    /// <inheritdoc cref="SceneEnvironment.VolumetricFogStartHeight"/>
    [Export(Range = "-1024,8192,0.1")]
    public float VolumetricFogStartHeight
    {
        get => Settings.VolumetricFogStartHeight;
        set => Settings.VolumetricFogStartHeight = value;
    }

    /// <inheritdoc cref="SceneEnvironment.VolumetricFogDetailSpread"/>
    [Export(Range = "0.5,6,0.01")]
    public float VolumetricFogDetailSpread
    {
        get => Settings.VolumetricFogDetailSpread;
        set => Settings.VolumetricFogDetailSpread = value;
    }

    /// <inheritdoc cref="SceneEnvironment.VolumetricFogAmbientInject"/>
    [Export(Range = "0,16,0.01")]
    public float VolumetricFogAmbientInject
    {
        get => Settings.VolumetricFogAmbientInject;
        set => Settings.VolumetricFogAmbientInject = value;
    }

    /// <inheritdoc cref="SceneEnvironment.VolumetricFogAnalyticLight"/>
    [Export(Range = "0,1,0.01")]
    public float VolumetricFogAnalyticLight
    {
        get => Settings.VolumetricFogAnalyticLight;
        set => Settings.VolumetricFogAnalyticLight = value;
    }

    /// <inheritdoc cref="SceneEnvironment.VolumetricFogSkyAffect"/>
    [Export(Range = "0,1,0.01")]
    public float VolumetricFogSkyAffect
    {
        get => Settings.VolumetricFogSkyAffect;
        set => Settings.VolumetricFogSkyAffect = value;
    }

    /// <inheritdoc cref="SceneEnvironment.VolumetricFogTemporalReprojectionEnabled"/>
    [Export]
    public bool VolumetricFogTemporalReprojectionEnabled
    {
        get => Settings.VolumetricFogTemporalReprojectionEnabled;
        set => Settings.VolumetricFogTemporalReprojectionEnabled = value;
    }

    /// <inheritdoc cref="SceneEnvironment.VolumetricFogTemporalReprojectionAmount"/>
    [Export(Range = "0.5,0.99,0.001")]
    public float VolumetricFogTemporalReprojectionAmount
    {
        get => Settings.VolumetricFogTemporalReprojectionAmount;
        set => Settings.VolumetricFogTemporalReprojectionAmount = value;
    }

    /// <inheritdoc cref="SceneEnvironment.VolumetricFogNoiseScale"/>
    [Export(Range = "0.5,256,0.1")]
    public float VolumetricFogNoiseScale
    {
        get => Settings.VolumetricFogNoiseScale;
        set => Settings.VolumetricFogNoiseScale = value;
    }

    /// <inheritdoc cref="SceneEnvironment.VolumetricFogNoiseStrength"/>
    [Export(Range = "0,1,0.01")]
    public float VolumetricFogNoiseStrength
    {
        get => Settings.VolumetricFogNoiseStrength;
        set => Settings.VolumetricFogNoiseStrength = value;
    }

    /// <inheritdoc cref="SceneEnvironment.FrameEnvironment"/>
    public FrameEnvironment FrameEnvironment => Settings.FrameEnvironment;

    /// <inheritdoc cref="SceneEnvironment.GetFrameEnvironment"/>
    public FrameEnvironment GetFrameEnvironment(bool volumetricFog, bool volumetricClouds = false) =>
        Settings.GetFrameEnvironment(volumetricFog, volumetricClouds);

    /// <inheritdoc cref="SceneEnvironment.CloudFrameData"/>
    public CloudFrameData CloudFrameData => Settings.CloudFrameData;

    /// <inheritdoc cref="SceneEnvironment.PostProcessSettings"/>
    public PostProcessSettings PostProcessSettings => Settings.PostProcessSettings;

    internal VolumetricCloudSettings VolumetricCloudSettings(CloudQuality quality) => Settings.VolumetricCloudSettings(quality);

    internal VolumetricFogSettings VolumetricFogSettings => Settings.VolumetricFogSettings;

    internal SkyEnvironment? SkyEnvironment => Settings.SkyEnvironment;

    internal SkyRadiance? Radiance => Settings.Radiance;

    internal EnvironmentMaps? SkyLightingMaps => Settings.SkyLightingMaps;

    internal int EnvironmentFlags(EnvironmentMaps? maps) => Settings.EnvironmentFlags(maps);

    internal void ResolvePhysicalSun(Sky sky, out Vector3 direction, out Vector3 color, out float intensity) =>
        Settings.ResolvePhysicalSun(sky, out direction, out color, out intensity);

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

    /// <summary>Drifts the sky's clouds with the wind (ADR 0297).</summary>
    protected override void OnProcess(in GameTime gameTime)
    {
        base.OnProcess(gameTime);
        Settings.Advance(gameTime.DeltaTime);
    }

    protected override void OnExitTree()
    {
        _world?.RemoveEnvironment(this);
        _world = null;
        base.OnExitTree();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            Settings.ReleaseSky();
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

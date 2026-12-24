using System.Numerics;

namespace MainframeEngine;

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
/// The sky of a <see cref="SceneEnvironment"/>: procedural gradient + sun, an equirectangular panorama,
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

    /// <summary>World direction towards the moon (runtime; set by <see cref="Ecs.DayCycle"/>).</summary>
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
    /// How fast the layer drifts, in metres per second, along <see cref="SceneEnvironment.WindDirection"/> projected onto
    /// XZ (<see cref="CloudOffset"/>).
    /// </summary>
    [Export(Range = "0,200,0.1")]
    public float CloudWindSpeed { get; set; } = 10f;

    /// <summary>How much the clouds shadow directional lights (0 = no shadows; the clouds still draw).</summary>
    [Export(Range = "0,1,0.01")]
    public float CloudShadowStrength { get; set; } = 1f;

    /// <summary>
    /// The layer's drift so far (world XZ, metres; runtime). The <see cref="SceneEnvironment"/> adds the wind every
    /// processed frame, so it pauses with the tree and follows the time scale; tests and cutscenes set it.
    /// </summary>
    public Vector2 CloudOffset { get; set; }

    /// <summary>
    /// The moon's illuminance on the clouds (linear; runtime): <see cref="Ecs.DayCycle"/> sets its moon light's colour ×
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

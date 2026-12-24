using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>
/// A sun and a moon over a day: what <see cref="DayNightCycle"/> is for nodes (docs/rendering/lights-of-entities.md#day-and-night). The two are entities with a
/// <see cref="DirectionalLightSource"/>, which it turns, colours and dims, and of which the higher one casts the shadows. It also follows the day with the ambient
/// light and the night sky of the <see cref="SceneEnvironment"/>. A world has one. No system is needed.
/// </summary>
/// <param name="sun">The light of the sun. It is the world's first directional light, so it is the sun of a physical sky.</param>
/// <param name="moon">The light of the moon.</param>
[Component]
public struct DayCycle(Entity sun, Entity moon) : IEntityReferences
{
    private const float ShadowSwapElevation = -4f;

    /// <summary>The light of the sun; null has none.</summary>
    public Entity Sun = sun;

    /// <summary>The light of the moon; null has none.</summary>
    public Entity Moon = moon;

    /// <summary>Hours since midnight. It goes on from 24 at 0.</summary>
    public float TimeOfDay = 12f;

    /// <summary>Real seconds that a day takes; 0 stops the clock.</summary>
    public float DayLengthSeconds;

    /// <summary>Degrees north of the equator.</summary>
    public float Latitude = 40f;

    /// <summary>1 to 365: how high the sun gets.</summary>
    public int DayOfYear = 172;

    /// <summary>Turns the path of the sun about the up axis.</summary>
    public float NorthDegrees;

    /// <summary>The lights change when the sun has moved this far, in degrees, so that shadows and sky are not made anew every frame.</summary>
    public float SunStepDegrees = 0.25f;

    /// <summary>The energy of the sun's light above the air.</summary>
    public float SunIlluminance = 1.2f;

    /// <summary>The energy of the moon's light when it is up and the sun is well down.</summary>
    public float MoonEnergy = 0.25f;

    /// <summary>The colour of the moon's light, sRGB.</summary>
    public Vector3 MoonColor = new(0.55f, 0.65f, 1f);

    /// <summary>The <see cref="SceneEnvironment.AmbientEnergy"/> by day.</summary>
    public float DayAmbient = 1f;

    /// <summary>The ambient energy at night, as a fraction of <see cref="DayAmbient"/>.</summary>
    public float NightAmbientFloor = 0.6f;

    private Vector3 _lastSun;
    private Settings _applied;

    /// <summary>With the lights still to be set.</summary>
    public DayCycle()
        : this(default, default)
    {
    }

    /// <summary>How high the sun is above the horizon, in degrees, as of the last step.</summary>
    public float SunElevation { readonly get; private set; }

    /// <summary>0 at night, 1 by day, smooth in between, as of the last step.</summary>
    public float Daylight { readonly get; private set; }

    /// <summary>The <see cref="TimeOfDay"/> of the last step.</summary>
    public float StepTimeOfDay { readonly get; private set; }

    /// <summary>How often the lights changed.</summary>
    public long SunSteps { readonly get; private set; }

    /// <summary>The settings of <paramref name="node"/>, without lights. Its <see cref="DayAmbient"/> is that of the environment.</summary>
    /// <param name="node">The node.</param>
    public static DayCycle From(DayNightCycle node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.Settings with { _applied = default, SunSteps = 0 };
    }

    /// <inheritdoc />
    public void VisitEntities(EntityVisitor visitor)
    {
        visitor.Visit(ref Sun);
        visitor.Visit(ref Moon);
    }

    // What the lights are made from besides the time.
    private readonly record struct Settings(bool Any, float Latitude, int DayOfYear, float NorthDegrees, float SunIlluminance, float MoonEnergy, Vector3 MoonColor, float DayAmbient, float NightAmbientFloor);

    /// <summary>The two lights after a step.</summary>
    internal readonly record struct Lights(Quaternion SunTurn, Vector3 SunColor, float SunEnergy, Vector4 SkyIlluminance, Quaternion MoonTurn, Vector3 MoonColor, float MoonEnergy, bool SunCasts);

    /// <summary>Hours from 0 to 24.</summary>
    internal static float Wrap(float hours)
    {
        var t = hours - 24f * MathF.Floor(hours / 24f);
        return t is >= 24f or < 0f ? 0f : t;
    }

    /// <summary>Lets time pass.</summary>
    internal void Advance(float delta)
    {
        if (DayLengthSeconds > 0f)
            TimeOfDay = Wrap(TimeOfDay + 24f * delta / DayLengthSeconds);
    }

    /// <summary>Whether the sun has moved far enough, or something was set.</summary>
    internal readonly bool IsDue()
    {
        if (!float.IsFinite(TimeOfDay))
            return false;
        if (_applied != SettingsNow)
            return true;
        var cos = Math.Clamp(Vector3.Dot(SolarPosition.SunDirection(Wrap(TimeOfDay), Latitude, DayOfYear, NorthDegrees), _lastSun), -1f, 1f);
        return MathF.Acos(cos) * (180f / MathF.PI) >= SunStepDegrees;
    }

    private readonly Settings SettingsNow => new(true, Latitude, DayOfYear, NorthDegrees, SunIlluminance, MoonEnergy, MoonColor, DayAmbient, NightAmbientFloor);

    /// <summary>Works out the lights, and gives the environment its night.</summary>
    internal Lights Step(SceneEnvironment? environment)
    {
        var hours = Wrap(TimeOfDay);
        var sunDir = SolarPosition.SunDirection(hours, Latitude, DayOfYear, NorthDegrees);
        _applied = SettingsNow;
        _lastSun = sunDir;
        StepTimeOfDay = hours;
        SunSteps++;

        var elevation = Elevation(sunDir);
        SunElevation = elevation;
        Daylight = Mathf.SmoothStep(-8f, 4f, elevation);

        var sky = environment?.Sky is { Mode: SkyEnvironmentType.Physical } physical ? physical : null;
        var through = sunDir.Y < 0f ? Vector3.Zero : sky?.PhysicalSettings.SunTransmittance(sunDir) ?? Vector3.One;
        var most = MathF.Max(through.X, MathF.Max(through.Y, through.Z));

        var moonDir = SolarPosition.MoonDirection(hours, Latitude, DayOfYear, NorthDegrees);
        // Fades in over the first 5 degrees above the horizon, so moonrise after dark does not pop.
        var moon = Mathf.SmoothStep(-2f, -8f, elevation) * Mathf.SmoothStep(0f, 5f, Elevation(moonDir));

        if (sky is not null)
        {
            sky.MoonDirection = moonDir;
            sky.MoonColor = MoonEnergy > 0f ? MoonColor * moon : Vector3.Zero; // fades with the moon
            sky.StarsRotation = StarsRotation(Latitude, NorthDegrees, hours);
            sky.NightFactor = 1f - Daylight;
            sky.CloudMoonIlluminance = ColorSpace.SrgbToLinear(MoonColor) * (MoonEnergy * moon); // ADR 0297: the clouds' moonlight
        }

        environment?.AmbientEnergy = Mathf.Lerp(NightAmbientFloor, 1f, Daylight) * DayAmbient;

        return new Lights(LightRotation(sunDir), most > 0f ? ColorSpace.LinearToSrgb(through / most) : Vector3.One, SunIlluminance * most, new Vector4(1f, 1f, 1f, SunIlluminance),
            LightRotation(moonDir), MoonColor, MoonEnergy * moon, elevation > ShadowSwapElevation);

        static float Elevation(Vector3 direction) => MathF.Asin(Math.Clamp(direction.Y, -1f, 1f)) * (180f / MathF.PI);
    }

    // The sky's turn about the celestial pole (north tilted up by the latitude), 15 degrees an hour, east to west like the
    // sun (SolarPosition's frame: north is -Z rotated about +Y by northDegrees).
    private static Quaternion StarsRotation(float latitude, float northDegrees, float hours)
    {
        var (sinLat, cosLat) = MathF.SinCos(Math.Clamp(latitude, -90f, 90f) * (MathF.PI / 180f));
        var (sinN, cosN) = MathF.SinCos(northDegrees * (MathF.PI / 180f));
        var pole = new Vector3(-cosLat * sinN, sinLat, -cosLat * cosN);
        return Quaternion.CreateFromAxisAngle(pole, -15f * hours * (MathF.PI / 180f));
    }

    // The light shines along its -Z axis, so -Z points away from the body.
    private static Quaternion LightRotation(Vector3 towardsBody) =>
        Transform3D.BasisLookingAlong(-towardsBody, MathF.Abs(towardsBody.Y) > 0.999f ? Vector3.UnitZ : Vector3.UnitY)
            .GetRotation();
}

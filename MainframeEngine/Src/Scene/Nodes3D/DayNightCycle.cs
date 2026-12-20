using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// A sun and a moon over a day. Owns two <see cref="DirectionalLight3D"/> children (the sun first, so it stays the
/// world's first directional light and the physical sky's sun), colours the sun from the atmosphere, hands the shadow
/// cascades to whichever of the two is up, follows the daylight with the world's ambient energy and drives a physical
/// sky's night (glow and stars by <see cref="Sky.NightFactor"/>, the moon disc, the stars' turn). Lights change only
/// when the sun has moved <see cref="SunStepDegrees"/>, so cached shadow cascades and the sky's bake stay stable
/// between steps. Put it where the lights should live (the lights are placed by direction only).
/// </summary>
[EditorIcon("sun")]
public class DayNightCycle : Node
{
    private const float ShadowSwapElevation = -4f;

    private float _timeOfDay = 12f;
    private bool _applied;
    private float _nightAmbientFloor = 0.6f;
    private Vector3 _moonColor = new(0.55f, 0.65f, 1f);
    private float _moonEnergy = 0.25f;
    private float _sunIlluminance = 1.2f;
    private float _northDegrees;
    private int _dayOfYear = 172;
    private float _latitude = 40f;
    private Vector3 _lastSunDirection;
    private WorldEnvironment? _environment;
    private float _dayAmbient = 1f;

    public DayNightCycle()
    {
        Sun = new DirectionalLight3D { Name = "Sun" };
        Moon = new DirectionalLight3D { Name = "Moon", Energy = 0f, CastsShadows = false };
        AddChild(Sun);
        AddChild(Moon);
    }

    /// <summary>
    /// The cycle a node follows (the light probes' relight, a reflection probe's <c>SunStep</c> updates): the node at
    /// <paramref name="path"/> from <paramref name="from"/>, or with an empty path the first cycle in
    /// <paramref name="from"/>'s scene (its topmost ancestor below the viewport). Null: none.
    /// </summary>
    internal static DayNightCycle? Find(Node from, NodePath path)
    {
        if (!path.IsEmpty)
            return from.GetNodeOrNull<DayNightCycle>(path);
        Node root = from;
        while (root.Parent is { } parent and not SceneViewport)
            root = parent;
        return First(root);
    }

    private static DayNightCycle? First(Node node)
    {
        if (node is DayNightCycle cycle)
            return cycle;
        foreach (var child in node.Children)
            if (First(child) is { } found)
                return found;
        return null;
    }

    /// <summary>The sun light (the world's first directional light).</summary>
    public DirectionalLight3D Sun { get; }

    /// <summary>The moon light.</summary>
    public DirectionalLight3D Moon { get; }

    /// <summary>Hours since midnight; the setter wraps into [0, 24).</summary>
    [Export(Range = "0,24,0.01")]
    public float TimeOfDay
    {
        get => _timeOfDay;
        set
        {
            if (!float.IsFinite(value))
                return;
            var t = value - 24f * MathF.Floor(value / 24f);
            _timeOfDay = t >= 24f || t < 0f ? 0f : t;
        }
    }

    /// <summary>Real seconds per 24 hours; 0 (default) pauses the clock.</summary>
    [Export]
    public float DayLengthSeconds { get; set; }

    /// <summary>Observer latitude in degrees (north positive).</summary>
    [Export(Range = "-90,90,0.1")]
    public float Latitude
    {
        get => _latitude;
        set
        {
            if (_latitude == value)
                return;
            _latitude = value;
            _applied = false; // the next Apply() steps with the new value
        }
    }

    /// <summary>Day of the year (1-365); sets the solar declination.</summary>
    [Export(Range = "1,365,1")]
    public int DayOfYear
    {
        get => _dayOfYear;
        set
        {
            if (_dayOfYear == value)
                return;
            _dayOfYear = value;
            _applied = false; // the next Apply() steps with the new value
        }
    }

    /// <summary>Rotates the sun's path about the world's up axis.</summary>
    [Export]
    public float NorthDegrees
    {
        get => _northDegrees;
        set
        {
            if (_northDegrees == value)
                return;
            _northDegrees = value;
            _applied = false; // the next Apply() steps with the new value
        }
    }

    /// <summary>The sun must move this far (degrees) before the lights change.</summary>
    [Export(Range = "0.01,5,0.01")]
    public float SunStepDegrees { get; set; } = 0.25f;

    /// <summary>The sun's light energy at full transmittance.</summary>
    [Export(Range = "0,16,0.01")]
    public float SunIlluminance
    {
        get => _sunIlluminance;
        set
        {
            if (_sunIlluminance == value)
                return;
            _sunIlluminance = value;
            _applied = false; // the next Apply() steps with the new value
        }
    }

    /// <summary>The moon's light energy when it is up and the sun is well down (stylized).</summary>
    [Export(Range = "0,16,0.01")]
    public float MoonEnergy
    {
        get => _moonEnergy;
        set
        {
            if (_moonEnergy == value)
                return;
            _moonEnergy = value;
            _applied = false; // the next Apply() steps with the new value
        }
    }

    /// <summary>The moon light's colour, sRGB.</summary>
    [Export]
    public Vector3 MoonColor
    {
        get => _moonColor;
        set
        {
            if (_moonColor == value)
                return;
            _moonColor = value;
            _applied = false; // the next Apply() steps with the new value
        }
    }

    /// <summary>The world's ambient energy at night, as a fraction of its day value.</summary>
    [Export(Range = "0,1,0.01")]
    public float NightAmbientFloor
    {
        get => _nightAmbientFloor;
        set
        {
            if (_nightAmbientFloor == value)
                return;
            _nightAmbientFloor = value;
            _applied = false; // the next Apply() steps with the new value
        }
    }

    /// <summary>The sun's elevation above the horizon in degrees, as of the last step.</summary>
    public float SunElevation { get; private set; }

    /// <summary>0 at night, 1 by day, smooth through twilight, as of the last step.</summary>
    public float Daylight { get; private set; }

    /// <summary>How many steps have been applied (a benchmark and the probe relight read it).</summary>
    public long SunSteps { get; private set; }

    /// <summary>The <see cref="TimeOfDay"/> of the last step (the probe relight's sun keys need the hour, not the direction).</summary>
    public float StepTimeOfDay { get; private set; }

    protected override void OnReady()
    {
        base.OnReady();
        _environment = GetWorld3D()?.Environment;
        if (_environment is not null)
            _dayAmbient = _environment.AmbientEnergy;
        if (!SunLeads())
            Log.Warning($"[DayNightCycle] '{Name}': another directional light is registered first, so it, not the Sun, drives the physical sky and the shadow cascades. Add the cycle before other directional lights.");
        Apply();
    }

    /// <summary>True when the world's first directional light is this cycle's sun (or the world has none to compare).</summary>
    internal bool SunLeads() =>
        GetWorld3D()?.Lights.DirectionalLights is not { Count: > 0 } lights || ReferenceEquals(lights[0], Sun.Light);

    protected override void OnProcess(in GameTime gameTime)
    {
        base.OnProcess(gameTime);
        if (DayLengthSeconds > 0f)
            TimeOfDay += 24f * gameTime.DeltaTime / DayLengthSeconds;
        Apply();
    }

    internal void Apply()
    {
        var sunDir = SolarPosition.SunDirection(_timeOfDay, Latitude, DayOfYear, NorthDegrees);
        if (_applied)
        {
            var cos = Math.Clamp(Vector3.Dot(sunDir, _lastSunDirection), -1f, 1f);
            if (MathF.Acos(cos) * (180f / MathF.PI) < SunStepDegrees)
                return;
        }

        _applied = true;
        _lastSunDirection = sunDir;
        StepTimeOfDay = _timeOfDay;
        SunSteps++;

        var elevation = MathF.Asin(Math.Clamp(sunDir.Y, -1f, 1f)) * (180f / MathF.PI);
        SunElevation = elevation;
        Daylight = Mathf.SmoothStep(-8f, 4f, elevation);

        var t = sunDir.Y < 0f ? Vector3.Zero : Vector3.One;
        if (_environment?.Sky is { Mode: SkyEnvironmentType.Physical } sky)
            t = sky.PhysicalSettings.SunTransmittance(sunDir);
        var m = MathF.Max(t.X, MathF.Max(t.Y, t.Z));
        Sun.Rotation = LightRotation(sunDir);
        Sun.Color = m > 0f ? ColorSpace.LinearToSrgb(t / m) : Vector3.One;
        Sun.Energy = SunIlluminance * m;
        Sun.SkyIlluminance = new Vector4(1f, 1f, 1f, SunIlluminance);

        var moonDir = SolarPosition.MoonDirection(_timeOfDay, Latitude, DayOfYear, NorthDegrees);
        Moon.Rotation = LightRotation(moonDir);
        Moon.Color = MoonColor;
        var moonElevation = MathF.Asin(Math.Clamp(moonDir.Y, -1f, 1f)) * (180f / MathF.PI);
        // Fades in over the first 5 degrees above the horizon, so moonrise after dark does not pop.
        Moon.Energy = MoonEnergy * Mathf.SmoothStep(-2f, -8f, elevation) * Mathf.SmoothStep(0f, 5f, moonElevation);

        if (_environment?.Sky is { Mode: SkyEnvironmentType.Physical } night)
        {
            night.MoonDirection = moonDir;
            night.MoonColor = MoonEnergy > 0f ? MoonColor * (Moon.Energy / MoonEnergy) : Vector3.Zero; // fades with the moon
            night.StarsRotation = StarsRotation(Latitude, NorthDegrees, _timeOfDay);
            night.NightFactor = 1f - Daylight;
            night.CloudMoonIlluminance = ColorSpace.SrgbToLinear(MoonColor) * Moon.Energy; // ADR 0297: the clouds' moonlight
        }

        var sunCasts = elevation > ShadowSwapElevation;
        Sun.CastsShadows = sunCasts;
        Moon.CastsShadows = !sunCasts;

        if (_environment is not null)
            _environment.AmbientEnergy = Mathf.Lerp(NightAmbientFloor, 1f, Daylight) * _dayAmbient;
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

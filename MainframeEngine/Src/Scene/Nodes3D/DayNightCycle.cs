using System.Numerics;
using MainframeEngine.Ecs;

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
    private DayCycle _cycle = new();
    private WorldEnvironment? _environment;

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
        get => _cycle.TimeOfDay;
        set
        {
            if (float.IsFinite(value))
                _cycle.TimeOfDay = DayCycle.Wrap(value);
        }
    }

    /// <summary>Real seconds per 24 hours; 0 (default) pauses the clock.</summary>
    [Export]
    public float DayLengthSeconds
    {
        get => _cycle.DayLengthSeconds;
        set => _cycle.DayLengthSeconds = value;
    }

    /// <summary>Observer latitude in degrees (north positive).</summary>
    [Export(Range = "-90,90,0.1")]
    public float Latitude
    {
        get => _cycle.Latitude;
        set => _cycle.Latitude = value;
    }

    /// <summary>Day of the year (1-365); sets the solar declination.</summary>
    [Export(Range = "1,365,1")]
    public int DayOfYear
    {
        get => _cycle.DayOfYear;
        set => _cycle.DayOfYear = value;
    }

    /// <summary>Rotates the sun's path about the world's up axis.</summary>
    [Export]
    public float NorthDegrees
    {
        get => _cycle.NorthDegrees;
        set => _cycle.NorthDegrees = value;
    }

    /// <summary>The sun must move this far (degrees) before the lights change.</summary>
    [Export(Range = "0.01,5,0.01")]
    public float SunStepDegrees
    {
        get => _cycle.SunStepDegrees;
        set => _cycle.SunStepDegrees = value;
    }

    /// <summary>The sun's light energy at full transmittance.</summary>
    [Export(Range = "0,16,0.01")]
    public float SunIlluminance
    {
        get => _cycle.SunIlluminance;
        set => _cycle.SunIlluminance = value;
    }

    /// <summary>The moon's light energy when it is up and the sun is well down (stylized).</summary>
    [Export(Range = "0,16,0.01")]
    public float MoonEnergy
    {
        get => _cycle.MoonEnergy;
        set => _cycle.MoonEnergy = value;
    }

    /// <summary>The moon light's colour, sRGB.</summary>
    [Export]
    public Vector3 MoonColor
    {
        get => _cycle.MoonColor;
        set => _cycle.MoonColor = value;
    }

    /// <summary>The world's ambient energy at night, as a fraction of its day value.</summary>
    [Export(Range = "0,1,0.01")]
    public float NightAmbientFloor
    {
        get => _cycle.NightAmbientFloor;
        set => _cycle.NightAmbientFloor = value;
    }

    /// <summary>The sun's elevation above the horizon in degrees, as of the last step.</summary>
    public float SunElevation => _cycle.SunElevation;

    /// <summary>0 at night, 1 by day, smooth through twilight, as of the last step.</summary>
    public float Daylight => _cycle.Daylight;

    /// <summary>How many steps have been applied (a benchmark and the probe relight read it).</summary>
    public long SunSteps => _cycle.SunSteps;

    /// <summary>The <see cref="TimeOfDay"/> of the last step (the probe relight's sun keys need the hour, not the direction).</summary>
    public float StepTimeOfDay => _cycle.StepTimeOfDay;

    /// <summary>All of them, for an entity.</summary>
    internal DayCycle Settings => _cycle;

    protected override void OnReady()
    {
        base.OnReady();
        _environment = GetWorld3D()?.Environment;
        if (_environment is not null)
            _cycle.DayAmbient = _environment.AmbientEnergy;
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
        _cycle.Advance(gameTime.DeltaTime);
        Apply();
    }

    internal void Apply()
    {
        if (!_cycle.IsDue())
            return;
        var lights = _cycle.Step(_environment?.Settings);
        (Sun.Rotation, Sun.Color, Sun.Energy, Sun.SkyIlluminance) = (lights.SunTurn, lights.SunColor, lights.SunEnergy, lights.SkyIlluminance);
        (Moon.Rotation, Moon.Color, Moon.Energy) = (lights.MoonTurn, lights.MoonColor, lights.MoonEnergy);
        Sun.CastsShadows = lights.SunCasts;
        Moon.CastsShadows = !lights.SunCasts;
    }
}

using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo;

/// <summary>Walks back and forth along X.</summary>
[Component]
public struct Stroll()
{
    /// <summary>In metres, to either side.</summary>
    public float Range = 3f;

    public float Speed = 1f;

    internal float Time;
    internal Vector3? Start;
    internal float Velocity; // along X
}

/// <summary>The camera of the street, which can circle it or aim at the terminal.</summary>
[Component]
public struct StreetCamera
{
    /// <summary>Where the crosshair is held.</summary>
    public Vector3 Aim;

    internal float Angle;
    internal LocalTransform? Start;
    internal Quaternion? BeforeAiming;
}

/// <summary>A gate that slides up while it is open.</summary>
[Component]
public struct SlidingGate
{
    /// <summary>How far, in metres.</summary>
    public float Lift;

    internal bool Open;
    internal float? Closed; // the height it stands at
}

/// <summary>A label that the "Fixed-size debug tags" switch shows.</summary>
[Component]
public struct DebugTag
{
    public static readonly Color Shown = new(130 / 255f, 1f, 170 / 255f);
    public static readonly Color Hidden = Shown with { A = 0f };
}

/// <summary>On the page with the switches.</summary>
[Component]
public struct StreetPanel;

/// <summary>On the screen of the terminal.</summary>
[Component]
public struct GateScreen;

/// <summary>What the switches of the page say, for the systems that follow them.</summary>
public struct StreetSwitches
{
    public bool Occlusion, Scale, Tags, Orbit, Crosshair;
}

/// <summary>
/// The World UI scene: the walkers and their health bars, the gate and its terminal, and the switches for marker occlusion and distance scale, the debug tags and a slow
/// orbit. The <c>aim</c> action (Tab) has the terminal take a crosshair in the middle of the screen instead of the mouse: the camera aims at it, and <c>use</c> clicks.
/// </summary>
public static partial class WorldUiSystems
{
    private static readonly StringName s_gate = "gate", s_open = "open", s_occlusion = "occlusion", s_scale = "scale", s_tags = "tags", s_orbit = "orbit", s_crosshair = "crosshair";

    public static void AddTo(SceneTree tree)
    {
        tree.World.SetResource(default(StreetSwitches));
        AddSystems(tree.Schedules);
    }

    [System]
    private static void Walk(ref LocalTransform place, ref Stroll walk, ref UiMarker plate, Res<ScheduleTime> time)
    {
        var start = walk.Start ??= place.Translation;
        walk.Time += (float)time.Value.Delta;
        var (sin, cos) = MathF.SinCos(walk.Time * walk.Speed / walk.Range);
        place.Translation = start + new Vector3(sin * walk.Range, 0, 0);
        walk.Velocity = cos * walk.Speed;
        plate.Value = 0.55f + 0.45f * MathF.Cos(walk.Time * 0.35f * walk.Speed);
    }

    [System, After(typeof(WorldUiSystems), nameof(Walk)), Before(typeof(Figures), "Step")]
    private static void ShowWalk(ref Figure figure, in Parent walker, Lookup<Stroll> walks)
    {
        if (walks.TryGet(walker.Value, out var walk))
            figure.Velocity = new Vector3(walk.Velocity, 0, 0);
    }

    [System]
    [With(typeof(StreetPanel))]
    private static void Read(Entity page, ResMut<UiPages> pages, ResMut<StreetSwitches> switches, Res<InputState> input)
    {
        var values = pages.Value[page];
        ref var now = ref switches.Value;
        if (!values.Get<bool>(s_ready))
        {
            values.Set(s_ready, true);
            now = new StreetSwitches { Occlusion = true, Scale = true };
        }
        else
        {
            now = now with { Occlusion = values.Get<bool>(s_occlusion), Scale = values.Get<bool>(s_scale), Tags = values.Get<bool>(s_tags), Orbit = values.Get<bool>(s_orbit) };
        }

        if (input.Value.IsActionJustPressed("aim"))
        {
            now.Crosshair = !now.Crosshair;
            now.Orbit &= !now.Crosshair;
        }

        values.Set(s_occlusion, now.Occlusion);
        values.Set(s_scale, now.Scale);
        values.Set(s_tags, now.Tags);
        values.Set(s_orbit, now.Orbit);
        values.Set(s_crosshair, now.Crosshair);
    }

    private static readonly StringName s_ready = "ready";

    [System, After(typeof(WorldUiSystems), nameof(Read))]
    [With(typeof(Stroll))]
    private static void ShowPlates(in UiMarker plate, Res<StreetSwitches> switches)
    {
        if (plate.Style.Value is not { } style) // which they share
            return;
        style.Occlusion = switches.Value.Occlusion ? MarkerOcclusion.Physics : MarkerOcclusion.None;
        style.ScaleWithDistance = switches.Value.Scale;
    }

    [System, After(typeof(WorldUiSystems), nameof(Read))]
    [With(typeof(DebugTag))]
    private static void ShowTags(ref TextLabel tag, Res<StreetSwitches> switches) => tag.Color = switches.Value.Tags ? DebugTag.Shown : DebugTag.Hidden;

    [System, After(typeof(WorldUiSystems), nameof(Read))]
    private static void MoveCamera(ref LocalTransform place, ref StreetCamera camera, Res<StreetSwitches> switches, Res<ScheduleTime> time)
    {
        var start = camera.Start ??= place;
        if (switches.Value.Crosshair)
        {
            camera.BeforeAiming ??= place.Rotation;
            place.Rotation = EntityBuild.Facing(place.Translation, camera.Aim);
            return;
        }

        place.Rotation = camera.BeforeAiming ?? place.Rotation;
        camera.BeforeAiming = null;
        if (!switches.Value.Orbit)
            return;
        camera.Angle += (float)time.Value.Delta * 0.25f;
        var radius = new Vector2(start.Translation.X, start.Translation.Z).Length();
        place.Translation = new Vector3(MathF.Sin(camera.Angle) * radius, start.Translation.Y, MathF.Cos(camera.Angle) * radius);
        place.Rotation = EntityBuild.Facing(place.Translation, new Vector3(0, 1.5f, 0));
    }

    [System]
    private static void SlideGate(ref LocalTransform place, ref SlidingGate gate, EventReader<UiAction> actions, Res<ScheduleTime> time)
    {
        foreach (ref readonly var it in actions)
            gate.Open ^= it.Action == s_gate;
        var closed = gate.Closed ??= place.Translation.Y;
        var step = (float)time.Value.Delta * 2.5f;
        place.Translation.Y += Math.Clamp(closed + (gate.Open ? gate.Lift : 0f) - place.Translation.Y, -step, step);
    }

    [System, After(typeof(WorldUiSystems), nameof(SlideGate))]
    private static void TellGate(in SlidingGate gate, ResMut<UiPages> pages, Res<SceneEntities> scene)
    {
        if (scene.Value.Find("screen") is { IsNull: false } screen)
            pages.Value[screen].Set(s_open, gate.Open);
    }

    [System, After(typeof(WorldUiSystems), nameof(Read))]
    [With(typeof(GateScreen))]
    private static void ShowScreen(Entity screen, ref UiPanel panel, Res<StreetSwitches> switches, ResMut<UiPages> pages)
    {
        panel.InputMode = switches.Value.Crosshair ? PanelInputMode.Crosshair : PanelInputMode.Mouse;
        pages.Value[screen].Set(s_crosshair, switches.Value.Crosshair);
    }
}

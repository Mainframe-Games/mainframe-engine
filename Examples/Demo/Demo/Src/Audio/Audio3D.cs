using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo;

/// <summary>Goes around the up axis at its height.</summary>
[Component]
public struct Orbiting
{
    /// <summary>In metres.</summary>
    public float Radius;

    internal float Angle;
}

/// <summary>Circles on the ground around the listener: how far it hears, and where the speaker goes.</summary>
[Component]
public struct Rings
{
    /// <summary>In metres.</summary>
    public float Range, Path;
}

/// <summary>The Audio 3D scene: the speaker's round, and the controls for its attenuation model, low-pass, Doppler and speed.</summary>
public static partial class Audio3D
{
    private const float LowPassHz = 1200f;
    private static readonly StringName s_model = "model", s_lowPass = "lowpass", s_doppler = "doppler", s_speed = "speed";

    [System]
    private static void Orbit(ref LocalTransform place, ref Orbiting orbit, ref AudioEmitter3D emitter, ResMut<UiPages> pages, Res<SceneEntities> scene, Res<ScheduleTime> time)
    {
        var values = pages.Value[scene.Value["panel"]];
        emitter.AttenuationModel = (AttenuationModel)values.Get(s_model, (int)AttenuationModel.Inverse);
        emitter.LowPassAtMaxDistance = values.Get(s_lowPass, true) ? LowPassHz : 0f;
        emitter.DopplerTracking = values.Get(s_doppler, true);
        orbit.Angle += float.DegreesToRadians(values.Get(s_speed, 40f)) * (float)time.Value.Delta;
        place.Translation = new Vector3(MathF.Cos(orbit.Angle) * orbit.Radius, place.Translation.Y, MathF.Sin(orbit.Angle) * orbit.Radius);
    }

    [System]
    private static void DrawRings(in LocalTransform place, in Rings rings, ResMut<DebugLines> lines)
    {
        lines.Value.AddCircle(Transform3D.Identity, place.Translation, Vector3.UnitX, Vector3.UnitZ, rings.Range, new Vector4(0.4f, 0.7f, 1f, 0.6f));
        lines.Value.AddCircle(Transform3D.Identity, place.Translation, Vector3.UnitX, Vector3.UnitZ, rings.Path, new Vector4(1f, 1f, 1f, 0.22f));
    }
}

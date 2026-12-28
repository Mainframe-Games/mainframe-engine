using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace MyGame;

/// <summary>A component: data only. An entity that has it turns, because <see cref="SpinSystems"/> says so. [Component] lets scene files hold it.</summary>
[Component]
public struct Spinner
{
    /// <summary>Speed around Y, in degrees per second.</summary>
    public float DegreesPerSecond;
}

/// <summary>What the game does with spinners, each frame. Parameters say what a system reads (in, Res) and writes (ref, ResMut).</summary>
public static partial class SpinSystems
{
    /// <summary>The "spin_faster" and "spin_slower" actions come from the input map in project.mfproj.</summary>
    [System]
    private static void Steer(ref Spinner spinner, Res<InputState> input, Res<ScheduleTime> time) =>
        spinner.DegreesPerSecond += input.Value.GetAxis("spin_slower", "spin_faster") * 90f * (float)time.Value.Delta;

    [System, After(typeof(SpinSystems), nameof(Steer))]
    private static void Spin(ref LocalTransform transform, in Spinner spinner, Res<ScheduleTime> time)
    {
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, float.DegreesToRadians(spinner.DegreesPerSecond * (float)time.Value.Delta));
        transform.Rotation = Quaternion.Normalize(turn * transform.Rotation);
    }
}

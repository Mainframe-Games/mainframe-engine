using System.Numerics;
using System.Runtime.InteropServices;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Beach;

/// <summary>Something round that floats: a log along its Y axis, or a ball. Made by <see cref="Flotsam"/>.</summary>
[Component]
public struct Floater
{
    /// <summary>Metres.</summary>
    public float Radius;

    /// <summary>Metres from end to end; 0 for a ball.</summary>
    public float Length;

    /// <summary>In kg.</summary>
    public float Mass;

    /// <summary>Which of the bodies of the <see cref="Water"/> it is.</summary>
    public int Index;
}

/// <summary>What the water does to a <see cref="Floater"/>: lift, a drag towards its flow and the wind on what stands out of it, at <see cref="Points"/> places along it.</summary>
public static class Floating
{
    /// <summary>As FLOATING_POINTS in floating.slang.</summary>
    public const int Points = 4;

    private const float Gravity = 9.81f;
    private const float WaterDensity = 1025f;
    private const float AirDensity = 1.2f;

    // m/s: a breeze from the sea.
    private static readonly Vector3 s_wind = new(7f, 0f, 0.6f);

    /// <summary>A body as the kernels read it (floating.slang).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public record struct Body(Vector4 FromAndRadius, Vector4 To, Vector4 Speed, Vector4 Spin);

    /// <summary>A place along the body: 0 is one end and 1 the other.</summary>
    public static Vector3 At(in Floater floater, Vector3 middle, Quaternion rotation, float along) =>
        middle + Vector3.Transform(new Vector3(0f, (along - 0.5f) * floater.Length, 0f), rotation);

    /// <summary>The share of a lying cylinder that is under water when <paramref name="depth"/> of its height is, both from 0 to 1.</summary>
    public static float Submerged(float depth)
    {
        var angle = MathF.Acos(Math.Clamp(1f - 2f * depth, -1f, 1f));
        return (angle - MathF.Sin(angle) * MathF.Cos(angle)) / MathF.PI;
    }

    /// <summary>Changes the velocities by what the water does within <paramref name="delta"/> seconds.</summary>
    /// <param name="floater">The body.</param>
    /// <param name="middle">Where its middle is.</param>
    /// <param name="rotation">How it is turned.</param>
    /// <param name="water">The water at its points, as water_probe.comp writes it: height of the surface, depth, flow along x and z.</param>
    /// <param name="delta">Seconds.</param>
    /// <param name="linear">In m/s.</param>
    /// <param name="angular">In rad/s about the axes of the world.</param>
    /// <returns>The share of it that is under water; 0 leaves the velocities as they are.</returns>
    public static float Push(in Floater floater, Vector3 middle, Quaternion rotation, ReadOnlySpan<Vector4> water, float delta, ref Vector3 linear, ref Vector3 angular)
    {
        var (radius, length) = (floater.Radius, floater.Length);
        var volume = length > 0f ? MathF.PI * radius * radius * length : 4f / 3f * MathF.PI * radius * radius * radius;
        var axis = Vector3.Transform(Vector3.UnitY, rotation);
        var (impulse, turn, wet) = (Vector3.Zero, Vector3.Zero, 0f);
        for (var i = 0; i < Points; i++)
        {
            var (level, depth) = (water[i].X, water[i].Y);
            var place = At(floater, middle, rotation, (i + 0.5f) / Points);
            var under = depth <= 0f ? 0f : Submerged(Math.Clamp((level - place.Y + radius) / (2f * radius), 0f, 1f));
            if (under == 0f)
                continue;
            wet += under / Points;
            var arm = place - middle;
            var side = (length > 0f ? 2f * radius * length : MathF.PI * radius * radius) / Points * (1f - under);
            var past = s_wind - linear;
            var blown = 0.5f * AirDensity * side * past.Length() * delta * past;
            var lift = WaterDensity * volume / Points * under * Gravity * delta;

            // The drag of a cylinder across the flow. The share of the speed it takes away stays below 1, however fast the water is.
            var against = new Vector3(water[i].Z, 0f, water[i].W) - linear - Vector3.Cross(angular, arm);
            var rate = 0.6f + against.Length() * WaterDensity * volume / (floater.Mass * MathF.PI * radius);
            var follow = floater.Mass / Points * under * (1f - MathF.Exp(-rate * delta));
            var push = new Vector3(0f, lift, 0f) + follow * against + blown;
            impulse += push;
            turn += Vector3.Cross(arm, push);
        }

        if (wet == 0f)
            return 0f;
        linear += impulse / floater.Mass;

        // The inertia of a cylinder about its axis and across it, or of a ball.
        var about = floater.Mass * radius * radius * (length > 0f ? 0.5f : 0.4f);
        var across = length > 0f ? floater.Mass * (3f * radius * radius + length * length) / 12f : about;
        var rolled = axis * Vector3.Dot(turn, axis);
        angular += rolled / about + (turn - rolled) / across;
        angular *= MathF.Exp(-0.8f * wet * delta);
        return wet;
    }
}

public static partial class FloatingSystems
{
    [System(Schedule.FixedUpdate)]
    private static void Float(in Floater floater, in LocalTransform place, ref BodyVelocity3D velocity, Res<Water> water, Res<ScheduleTime> time)
    {
        water.Value.Place(floater, place, velocity, (float)time.Value.Delta);
        Floating.Push(floater, place.Translation, place.Rotation, water.Value.Probes(floater.Index), (float)time.Value.Delta, ref velocity.Linear, ref velocity.Angular);
    }
}

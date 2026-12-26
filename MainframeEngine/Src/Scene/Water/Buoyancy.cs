using System.Numerics;

namespace MainframeEngine;

/// <summary>What water does to something round: lift, and a drag towards its flow, at a few places along it.</summary>
internal static class Buoyancy
{
    /// <summary>Places along a body at which it asks for the water.</summary>
    public const int Points = 5;

    /// <summary>kg/m³.</summary>
    public const float WaterDensity = 1000f;

    /// <summary>A round body from <paramref name="From"/> to <paramref name="To"/> in the world.</summary>
    /// <param name="From">The middle of one end.</param>
    /// <param name="To">The middle of the other; the same place for a ball.</param>
    /// <param name="Radius">In metres.</param>
    /// <param name="Mass">In kg.</param>
    /// <param name="Pivot">Its centre of mass.</param>
    public readonly record struct Body(Vector3 From, Vector3 To, float Radius, float Mass, Vector3 Pivot)
    {
        public float Length => Vector3.Distance(From, To);

        public float Volume => Length > Radius * 0.01f ? MathF.PI * Radius * Radius * Length : 4f / 3f * MathF.PI * Radius * Radius * Radius;

        public Vector3 Point(int i) => Vector3.Lerp(From, To, (i + 0.5f) / Points);
    }

    /// <summary>The share of a lying cylinder that is under water when <paramref name="depth"/> of its height is, both from 0 to 1.</summary>
    public static float Submerged(float depth)
    {
        var angle = MathF.Acos(Math.Clamp(1f - 2f * depth, -1f, 1f));
        return (angle - MathF.Sin(angle) * MathF.Cos(angle)) / MathF.PI;
    }

    /// <summary>Changes the velocities by what the water does within <paramref name="delta"/> seconds.</summary>
    /// <param name="body">The body.</param>
    /// <param name="water">The water at its <see cref="Points"/>; <c>default</c> where there is none.</param>
    /// <param name="gravity">In m/s², downwards.</param>
    /// <param name="drag">How much the flow holds it, 1 for something smooth.</param>
    /// <param name="delta">Seconds.</param>
    /// <param name="linear">In m/s.</param>
    /// <param name="angular">In rad/s about the axes of the world.</param>
    /// <returns>The share of it that is under water; 0 leaves the velocities as they are.</returns>
    public static float Push(in Body body, ReadOnlySpan<WaterSample> water, float gravity, float drag, float delta, ref Vector3 linear, ref Vector3 angular)
    {
        var (radius, mass, volume, length) = (body.Radius, body.Mass, body.Volume, body.Length);
        var (impulse, turn, wet) = (new Vector3(0f, -mass * gravity * delta, 0f), Vector3.Zero, 0f);
        for (var i = 0; i < Points; i++)
        {
            var place = body.Point(i);
            var under = water[i].ColumnDepth <= 0f ? 0f : Submerged(Math.Clamp((water[i].SurfaceHeight - place.Y + radius) / (2f * radius), 0f, 1f));
            if (under == 0f)
                continue;
            wet += under / Points;
            var arm = place - body.Pivot;
            var lift = WaterDensity * volume / Points * under * gravity * delta;

            // The drag of a cylinder across the flow. The share of the speed it takes away stays below 1, however fast the water is.
            var against = water[i].Flow - linear - Vector3.Cross(angular, arm);
            var rate = drag * (0.6f + against.Length() * WaterDensity * volume / (mass * MathF.PI * radius));
            var push = new Vector3(0f, lift, 0f) + mass / Points * under * (1f - MathF.Exp(-rate * delta)) * against;
            impulse += push;
            turn += Vector3.Cross(arm, push);
        }

        if (wet == 0f)
            return 0f;

        // What moves in water moves about as much water as it takes up along with it, or a light log would jump out like a ball. The step of the
        // physics adds the weight for the mass alone, so only the difference is given to it.
        var moving = mass + WaterDensity * volume * wet;
        linear += impulse / moving + new Vector3(0f, gravity * delta, 0f);

        // The inertia of a cylinder about its axis and across it, or of a ball.
        var axis = length > radius * 0.01f ? (body.To - body.From) / length : Vector3.UnitY;
        var about = mass * radius * radius * (length > 0f ? 0.5f : 0.4f);
        var across = length > 0f ? moving * (3f * radius * radius + length * length) / 12f : about;
        var rolled = axis * Vector3.Dot(turn, axis);
        angular += rolled / about + (turn - rolled) / across;
        angular *= MathF.Exp(-0.8f * drag * wet * delta);
        return wet;
    }
}

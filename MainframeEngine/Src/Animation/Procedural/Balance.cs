using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// The balance of a shoved body as a linear inverted pendulum (G1g.3): the body's mass on a massless leg of the hips'
/// height. Its capture point, where the weight would come to rest if a foot were put there, is the position plus the
/// velocity over ω = √(g / h). With the capture point inside the support of the planted feet the feet catch the push; outside
/// it, a foot has to step there. Pure math, no nodes; <see cref="ProceduralLocomotion3D"/> uses it.
/// </summary>
public static class Balance
{
    public const float Gravity = 9.81f;

    /// <summary>The support's reach around a planted foot (m): half a foot's width, a little more along it.</summary>
    public const float FootRadius = 0.1f;

    /// <summary>The share of ω a push decays at while its capture point is outside the support (the feet's friction).</summary>
    public const float UnsupportedDecay = 0.25f;

    /// <summary>The pendulum's natural frequency ω = √(g / h) (1/s) for a hip height <paramref name="height"/> (m).</summary>
    public static float Omega(float height) => MathF.Sqrt(Gravity / MathF.Max(height, 0.1f));

    /// <summary>Where a horizontal <paramref name="velocity"/> carries the weight before it rests: velocity / ω, flattened (m).</summary>
    public static Vector3 CaptureOffset(Vector3 velocity, float omega) => new Vector3(velocity.X, 0f, velocity.Z) / MathF.Max(omega, 1e-3f);

    /// <summary>
    /// How far <paramref name="point"/> is outside the support (m, 0 inside; flattened): the planted feet's contacts, the
    /// segment between them with both down, each grown by <paramref name="radius"/>. No foot down: no support (infinity).
    /// <paramref name="closest"/> is the support's point nearest to it.
    /// </summary>
    public static float Outside(Vector3 point, Vector3 left, bool leftDown, Vector3 right, bool rightDown, float radius, out Vector3 closest)
    {
        point.Y = 0f;
        left.Y = 0f;
        right.Y = 0f;
        if (!leftDown && !rightDown)
        {
            closest = point;
            return float.PositiveInfinity;
        }

        Vector3 nearest;
        if (leftDown && rightDown)
        {
            var along = right - left;
            var length = along.LengthSquared();
            var t = length > 1e-8f ? Math.Clamp(Vector3.Dot(point - left, along) / length, 0f, 1f) : 0f;
            nearest = left + along * t;
        }
        else
        {
            nearest = leftDown ? left : right;
        }

        var away = point - nearest;
        var distance = away.Length();
        if (distance <= radius)
        {
            closest = point;
            return 0f;
        }

        closest = nearest + away * (radius / distance);
        return distance - radius;
    }

    /// <summary>
    /// A push velocity after <paramref name="delta"/> seconds: caught by the support (<paramref name="supported"/>) it decays
    /// at ω (its capture point then rests on the support), otherwise at <see cref="UnsupportedDecay"/> of that, so the body
    /// carries on until a foot lands under it.
    /// </summary>
    public static Vector3 Settle(Vector3 push, float omega, bool supported, float delta)
    {
        var rate = omega * (supported ? 1f : UnsupportedDecay);
        return push * MathF.Exp(-rate * MathF.Max(delta, 0f));
    }
}

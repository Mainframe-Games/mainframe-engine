using System.Globalization;
using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// Three doubles (docs/engine/double-precision.md): positions and distances that a float would round, such as a place far from the origin of the
/// world or a sum over a long time. It has what <see cref="Vector3"/> has. A <see cref="Vector3"/> becomes one by itself; the way back rounds, so it is
/// a cast. Transforms, physics and the GPU use floats beside a <see cref="Ecs.WorldCell"/>: <see cref="Ecs.WorldPosition"/> converts.
/// </summary>
/// <param name="x">The part along X.</param>
/// <param name="y">The part along Y.</param>
/// <param name="z">The part along Z.</param>
public struct Vector3D(double x, double y, double z) : IEquatable<Vector3D>, IFormattable
{
    /// <summary>The part along X.</summary>
    public double X = x;


    /// <summary>The part along Y.</summary>
    public double Y = y;


    /// <summary>The part along Z.</summary>
    public double Z = z;

    /// <summary>The same number on every axis.</summary>
    public Vector3D(double value)
        : this(value, value, value)
    {
    }

    /// <summary>All 0.</summary>
    public static Vector3D Zero => default;

    /// <summary>All 1.</summary>
    public static Vector3D One => new(1);

    /// <summary>1 along X.</summary>
    public static Vector3D UnitX => new(1, 0, 0);

    /// <summary>1 along Y.</summary>
    public static Vector3D UnitY => new(0, 1, 0);

    /// <summary>1 along Z.</summary>
    public static Vector3D UnitZ => new(0, 0, 1);

    /// <summary>The parts by index, from 0.</summary>
    public double this[int index]
    {
        readonly get => index switch
        {
            0 => X,
            1 => Y,
            2 => Z,
            _ => throw new ArgumentOutOfRangeException(nameof(index)),
        };
        set
        {
            switch (index)
            {
                case 0:
                    X = value;
                    break;
                case 1:
                    Y = value;
                    break;
                case 2:
                    Z = value;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(index));
            }
        }
    }

    /// <summary>The length.</summary>
    public readonly double Length() => Math.Sqrt(LengthSquared());

    /// <summary>The length times itself, which is cheaper to compare.</summary>
    public readonly double LengthSquared() => Dot(this, this);

    /// <summary>The sum of the products of the parts.</summary>
    public static double Dot(Vector3D a, Vector3D b) => (a.X * b.X) + (a.Y * b.Y) + (a.Z * b.Z);

    /// <summary>The vector at right angles to both, by the right hand.</summary>
    public static Vector3D Cross(Vector3D a, Vector3D b) => new((a.Y * b.Z) - (a.Z * b.Y), (a.Z * b.X) - (a.X * b.Z), (a.X * b.Y) - (a.Y * b.X));

    /// <summary>How far two points are apart.</summary>
    public static double Distance(Vector3D a, Vector3D b) => (a - b).Length();

    /// <summary>That times itself, which is cheaper to compare.</summary>
    public static double DistanceSquared(Vector3D a, Vector3D b) => (a - b).LengthSquared();

    /// <summary>The same direction with length 1. Not a number for a vector without length, as <see cref="Vector3.Normalize(Vector3)"/>.</summary>
    public static Vector3D Normalize(Vector3D value) => value / value.Length();

    /// <summary>From <paramref name="a"/> at 0 to <paramref name="b"/> at 1, and on beyond them.</summary>
    public static Vector3D Lerp(Vector3D a, Vector3D b, double amount) => a + ((b - a) * amount);

    /// <summary>The smaller of each part.</summary>
    public static Vector3D Min(Vector3D a, Vector3D b) => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z));

    /// <summary>The larger of each part.</summary>
    public static Vector3D Max(Vector3D a, Vector3D b) => new(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z));

    /// <summary>Each part between those of <paramref name="min"/> and <paramref name="max"/>.</summary>
    public static Vector3D Clamp(Vector3D value, Vector3D min, Vector3D max) => Min(Max(value, min), max);

    /// <summary>Each part without its sign.</summary>
    public static Vector3D Abs(Vector3D value) => new(Math.Abs(value.X), Math.Abs(value.Y), Math.Abs(value.Z));

    public static Vector3D operator +(Vector3D a, Vector3D b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    public static Vector3D operator -(Vector3D a, Vector3D b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    public static Vector3D operator -(Vector3D value) => new(-value.X, -value.Y, -value.Z);

    public static Vector3D operator *(Vector3D a, Vector3D b) => new(a.X * b.X, a.Y * b.Y, a.Z * b.Z);

    public static Vector3D operator *(Vector3D value, double by) => new(value.X * by, value.Y * by, value.Z * by);

    public static Vector3D operator *(double by, Vector3D value) => value * by;

    public static Vector3D operator /(Vector3D a, Vector3D b) => new(a.X / b.X, a.Y / b.Y, a.Z / b.Z);

    public static Vector3D operator /(Vector3D value, double by) => new(value.X / by, value.Y / by, value.Z / by);

    /// <summary>Exact: every float is a double.</summary>
    public static implicit operator Vector3D(Vector3 value) => new(value.X, value.Y, value.Z);

    /// <summary>Rounds each part to the nearest float.</summary>
    public static explicit operator Vector3(Vector3D value) => new((float)value.X, (float)value.Y, (float)value.Z);

    public static bool operator ==(Vector3D a, Vector3D b) => a.X == b.X && a.Y == b.Y && a.Z == b.Z;

    public static bool operator !=(Vector3D a, Vector3D b) => !(a == b);

    public readonly bool Equals(Vector3D other) => X.Equals(other.X) && Y.Equals(other.Y) && Z.Equals(other.Z);

    public override readonly bool Equals(object? obj) => obj is Vector3D other && Equals(other);

    public override readonly int GetHashCode() => HashCode.Combine(X, Y, Z);

    public override readonly string ToString() => ToString(null, CultureInfo.InvariantCulture);

    public readonly string ToString(string? format, IFormatProvider? formatProvider) =>
        $"<{X.ToString(format, formatProvider)}, {Y.ToString(format, formatProvider)}, {Z.ToString(format, formatProvider)}>";
}

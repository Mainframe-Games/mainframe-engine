using System.Globalization;
using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// Two doubles (docs/engine/double-precision.md): positions and distances that a float would round. It has what <see cref="Vector2"/> has. A
/// <see cref="Vector2"/> becomes one by itself; the way back rounds, so it is a cast.
/// </summary>
/// <param name="x">The part along X.</param>
/// <param name="y">The part along Y.</param>
public struct Vector2D(double x, double y) : IEquatable<Vector2D>, IFormattable
{
    /// <summary>The part along X.</summary>
    public double X = x;


    /// <summary>The part along Y.</summary>
    public double Y = y;

    /// <summary>The same number on every axis.</summary>
    public Vector2D(double value)
        : this(value, value)
    {
    }

    /// <summary>All 0.</summary>
    public static Vector2D Zero => default;

    /// <summary>All 1.</summary>
    public static Vector2D One => new(1);

    /// <summary>1 along X.</summary>
    public static Vector2D UnitX => new(1, 0);

    /// <summary>1 along Y.</summary>
    public static Vector2D UnitY => new(0, 1);

    /// <summary>The parts by index, from 0.</summary>
    public double this[int index]
    {
        readonly get => index switch
        {
            0 => X,
            1 => Y,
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
    public static double Dot(Vector2D a, Vector2D b) => (a.X * b.X) + (a.Y * b.Y);

    /// <summary>The z of the 3D cross product: positive when <paramref name="b"/> is clockwise of <paramref name="a"/> on a canvas, whose Y points down.</summary>
    public static double Cross(Vector2D a, Vector2D b) => (a.X * b.Y) - (a.Y * b.X);

    /// <summary>How far two points are apart.</summary>
    public static double Distance(Vector2D a, Vector2D b) => (a - b).Length();

    /// <summary>That times itself, which is cheaper to compare.</summary>
    public static double DistanceSquared(Vector2D a, Vector2D b) => (a - b).LengthSquared();

    /// <summary>The same direction with length 1. Not a number for a vector without length, as <see cref="Vector2.Normalize(Vector2)"/>.</summary>
    public static Vector2D Normalize(Vector2D value) => value / value.Length();

    /// <summary>From <paramref name="a"/> at 0 to <paramref name="b"/> at 1, and on beyond them.</summary>
    public static Vector2D Lerp(Vector2D a, Vector2D b, double amount) => a + ((b - a) * amount);

    /// <summary>The smaller of each part.</summary>
    public static Vector2D Min(Vector2D a, Vector2D b) => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y));

    /// <summary>The larger of each part.</summary>
    public static Vector2D Max(Vector2D a, Vector2D b) => new(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));

    /// <summary>Each part between those of <paramref name="min"/> and <paramref name="max"/>.</summary>
    public static Vector2D Clamp(Vector2D value, Vector2D min, Vector2D max) => Min(Max(value, min), max);

    /// <summary>Each part without its sign.</summary>
    public static Vector2D Abs(Vector2D value) => new(Math.Abs(value.X), Math.Abs(value.Y));

    public static Vector2D operator +(Vector2D a, Vector2D b) => new(a.X + b.X, a.Y + b.Y);

    public static Vector2D operator -(Vector2D a, Vector2D b) => new(a.X - b.X, a.Y - b.Y);

    public static Vector2D operator -(Vector2D value) => new(-value.X, -value.Y);

    public static Vector2D operator *(Vector2D a, Vector2D b) => new(a.X * b.X, a.Y * b.Y);

    public static Vector2D operator *(Vector2D value, double by) => new(value.X * by, value.Y * by);

    public static Vector2D operator *(double by, Vector2D value) => value * by;

    public static Vector2D operator /(Vector2D a, Vector2D b) => new(a.X / b.X, a.Y / b.Y);

    public static Vector2D operator /(Vector2D value, double by) => new(value.X / by, value.Y / by);

    /// <summary>Exact: every float is a double.</summary>
    public static implicit operator Vector2D(Vector2 value) => new(value.X, value.Y);

    /// <summary>Rounds each part to the nearest float.</summary>
    public static explicit operator Vector2(Vector2D value) => new((float)value.X, (float)value.Y);

    public static bool operator ==(Vector2D a, Vector2D b) => a.X == b.X && a.Y == b.Y;

    public static bool operator !=(Vector2D a, Vector2D b) => !(a == b);

    public readonly bool Equals(Vector2D other) => X.Equals(other.X) && Y.Equals(other.Y);

    public override readonly bool Equals(object? obj) => obj is Vector2D other && Equals(other);

    public override readonly int GetHashCode() => HashCode.Combine(X, Y);

    public override readonly string ToString() => ToString(null, CultureInfo.InvariantCulture);

    public readonly string ToString(string? format, IFormatProvider? formatProvider) =>
        $"<{X.ToString(format, formatProvider)}, {Y.ToString(format, formatProvider)}>";
}

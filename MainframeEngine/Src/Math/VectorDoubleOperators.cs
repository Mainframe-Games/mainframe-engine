using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// A float vector times a double, which System.Numerics leaves out: <c>velocity * time.Value.Delta</c> stays a <see cref="Vector3"/>, as the sum it goes into
/// is one. The number is rounded to a float first.
/// </summary>
public static class VectorDoubleOperators
{
    extension(Vector2)
    {
        public static Vector2 operator *(Vector2 value, double by) => value * (float)by;

        public static Vector2 operator *(double by, Vector2 value) => value * (float)by;

        public static Vector2 operator /(Vector2 value, double by) => value / (float)by;
    }

    extension(Vector3)
    {
        public static Vector3 operator *(Vector3 value, double by) => value * (float)by;

        public static Vector3 operator *(double by, Vector3 value) => value * (float)by;

        public static Vector3 operator /(Vector3 value, double by) => value / (float)by;
    }
}

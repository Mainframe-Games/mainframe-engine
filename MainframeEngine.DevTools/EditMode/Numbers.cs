using System.Globalization;
using System.Numerics;

namespace MainframeEngine.DevTools;

/// <summary>Numbers, vectors and rotations as a row of numbers to type or drag.</summary>
internal static class Numbers
{
    /// <summary>How many numbers a value of a type is; 0 when it is none.</summary>
    public static int CountIn(Type type) =>
        type.IsEnum ? 0
        : type == typeof(Vector2) || type == typeof(Vector2I) || type == typeof(Vector2D) ? 2
        : type == typeof(Vector3) || type == typeof(Vector3D) || type == typeof(Quaternion) ? 3
        : type == typeof(Vector4) || type == typeof(Rect2) ? 4
        : Type.GetTypeCode(type) is >= TypeCode.SByte and <= TypeCode.Double ? 1
        : 0;

    public static bool AreWhole(Type type) => type == typeof(Vector2I) || Type.GetTypeCode(type) is >= TypeCode.SByte and <= TypeCode.UInt64;

    /// <summary>One of the numbers. Those of a rotation are its angles in degrees about X, Y and Z.</summary>
    public static double Get(object value, int index) => value switch
    {
        Vector2 v => v[index],
        Vector2I v => index == 0 ? v.X : v.Y,
        Vector3 v => v[index],
        Vector4 v => v[index],
        Vector2D v => v[index],
        Vector3D v => v[index],
        Rect2 v => index switch { 0 => v.Position.X, 1 => v.Position.Y, 2 => v.Size.X, _ => v.Size.Y },
        Quaternion q => ToDegrees(q)[index],
        _ => Convert.ToDouble(value, CultureInfo.InvariantCulture),
    };

    /// <summary>The value with one of its numbers changed; one that does not fit its type becomes the nearest that does.</summary>
    public static object With(object value, int index, double number)
    {
        switch (value)
        {
            case Vector2 v:
                v[index] = (float)number;
                return v;
            case Vector2I v:
                return index == 0 ? new Vector2I(Whole(number), v.Y) : new Vector2I(v.X, Whole(number));
            case Vector3 v:
                v[index] = (float)number;
                return v;
            case Vector2D v:
                v[index] = number;
                return v;
            case Vector3D v:
                v[index] = number;
                return v;
            case Vector4 v:
                v[index] = (float)number;
                return v;
            case Rect2 v:
                var parts = new Vector4(v.Position.X, v.Position.Y, v.Size.X, v.Size.Y) { [index] = (float)number };
                return new Rect2(parts.X, parts.Y, parts.Z, parts.W);
            case Quaternion q:
                var degrees = ToDegrees(q);
                degrees[index] = (float)number;
                return FromDegrees(degrees);
            case float:
                return (float)number;
            case double:
                return number;
            case byte:
                return (byte)Math.Clamp(Math.Round(number), byte.MinValue, byte.MaxValue);
            case sbyte:
                return (sbyte)Math.Clamp(Math.Round(number), sbyte.MinValue, sbyte.MaxValue);
            case short:
                return (short)Math.Clamp(Math.Round(number), short.MinValue, short.MaxValue);
            case ushort:
                return (ushort)Math.Clamp(Math.Round(number), ushort.MinValue, ushort.MaxValue);
            case int:
                return Whole(number);
            case uint:
                return (uint)Math.Clamp(Math.Round(number), uint.MinValue, uint.MaxValue);
            case long:
                return long.CreateSaturating(Math.Round(number));
            case ulong:
                return ulong.CreateSaturating(Math.Round(number));
            default:
                throw new ArgumentException($"{value.GetType()} is not made of numbers.", nameof(value));
        }
    }

    public static Quaternion FromDegrees(Vector3 degrees)
    {
        var half = degrees * (MathF.PI / 360f);
        return Quaternion.Normalize(
            new Quaternion(MathF.Sin(half.X), 0f, 0f, MathF.Cos(half.X))
            * new Quaternion(0f, MathF.Sin(half.Y), 0f, MathF.Cos(half.Y))
            * new Quaternion(0f, 0f, MathF.Sin(half.Z), MathF.Cos(half.Z)));
    }

    public static Vector3 ToDegrees(Quaternion rotation) => JointMath.EulerXYZ(rotation) * (180f / MathF.PI);

    public static string Format(double number) => (Math.Abs(number) < 0.0005 ? 0 : number).ToString("0.###", CultureInfo.InvariantCulture);

    private static int Whole(double number) => (int)Math.Clamp(Math.Round(number), int.MinValue, int.MaxValue);
}

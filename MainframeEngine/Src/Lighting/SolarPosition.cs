using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// Sun and moon directions from time of day, latitude and day of year. World +Y is up; with <c>northDegrees</c> 0 north
/// is -Z, east is +X and south is +Z. Positive <c>northDegrees</c> rotates that frame counter-clockwise seen from
/// above (right-handed about +Y, like <c>Quaternion.CreateFromAxisAngle(Vector3.UnitY, radians)</c>). Allocation-free;
/// results are finite unit vectors for any input.
/// </summary>
public static class SolarPosition
{
    private const float AxialTiltDegrees = 23.44f;
    private const float DaysPerYear = 365f;

    /// <summary>Unit vector towards the sun. <paramref name="hours"/> is solar time (12 = noon), wrapped into [0, 24).</summary>
    public static Vector3 SunDirection(float hours, float latitudeDegrees, int dayOfYear, float northDegrees)
    {
        hours = Wrap(hours, 24f);
        var day = ((dayOfYear % 365) + 365) % 365;
        var declination = -AxialTiltDegrees * MathF.Cos(2f * MathF.PI * (day + 10) / DaysPerYear) * (MathF.PI / 180f);
        var hourAngle = 15f * (hours - 12f) * (MathF.PI / 180f);
        var lat = Math.Clamp(latitudeDegrees, -90f, 90f) * (MathF.PI / 180f);

        var (sinLat, cosLat) = MathF.SinCos(lat);
        var (sinDec, cosDec) = MathF.SinCos(declination);
        var (sinH, cosH) = MathF.SinCos(hourAngle);

        // Local frame: east, north, up. Morning (negative hour angle) puts the sun in the east.
        var east = -cosDec * sinH;
        var north = sinDec * cosLat - cosDec * sinLat * cosH;
        var up = sinLat * sinDec + cosLat * cosDec * cosH;

        var (sinN, cosN) = MathF.SinCos(northDegrees * (MathF.PI / 180f));
        // World (x = east, z = -north), then rotated about +Y by northDegrees.
        var x = east;
        var z = -north;
        var v = new Vector3(x * cosN + z * sinN, up, -x * sinN + z * cosN);
        var len = v.Length();
        return len > 1e-6f ? v / len : Vector3.UnitY;
    }

    /// <summary>The sun's position 12 h later (stylized: a full moon every night, same declination model).</summary>
    public static Vector3 MoonDirection(float hours, float latitudeDegrees, int dayOfYear, float northDegrees) =>
        SunDirection(hours + 12f, latitudeDegrees, dayOfYear, northDegrees);

    private static float Wrap(float value, float period)
    {
        var r = value - period * MathF.Floor(value / period);
        return r >= period ? 0f : r; // float rounding can land exactly on the period
    }
}

using System.Numerics;
using System.Runtime.InteropServices;

namespace MainframeEngine;

/// <summary>A round body in the water that <see cref="SurfWater"/> gives way to, as press.comp.slang reads it.</summary>
/// <param name="From">The middle of one end.</param>
/// <param name="Radius">In metres.</param>
/// <param name="To">The middle of the other.</param>
/// <param name="Speed">Of its middle, in m/s.</param>
/// <param name="Spin">In rad/s about the axes that the places are in.</param>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct SurfPress(Vector3 From, float Radius, Vector3 To, float Pad0, Vector3 Speed, float Pad1, Vector3 Spin, float Pad2)
{
    /// <summary>The most that press a <see cref="SurfWater"/> at a time.</summary>
    public const int Most = 32;

    public SurfPress(Vector3 from, float radius, Vector3 to, Vector3 speed, Vector3 spin)
        : this(from, radius, to, 0f, speed, 0f, spin, 0f)
    {
    }

    /// <summary>In the axes of a square: from its middle at the level of the still sea, with x along <paramref name="axis"/>.</summary>
    public SurfPress Within(Vector3 middle, Vector2 axis)
    {
        Vector3 Turn(Vector3 v) => new(v.X * axis.X + v.Z * axis.Y, v.Y, v.Z * axis.X - v.X * axis.Y);
        return new SurfPress(Turn(From - middle), Radius, Turn(To - middle), Turn(Speed), Turn(Spin));
    }
}

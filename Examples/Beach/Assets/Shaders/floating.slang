module floating;
// What floats on the water: a round log from `from` to `to`, or a ball where both are the same place (Floating.cs).

/// The places along a body at which the water is read.
public static const int FLOATING_POINTS = 4;

public struct FloatingPush
{
    public int cells;      // of the water, along each side
    public float cellSize; // metres
    public float elapsed;  // seconds since the last frame
    public int bodies;     // that float
};

public struct FloatingBody
{
    public float3 from;
    public float radius;
    public float3 to;
    public float onSand; // 1 if the heights are above the sand and not above y = 0, as for feet
    public float3 speed; // m/s, of its middle
    float pad1;
    public float3 spin;  // rad/s about the axes of the world
    float pad2;

    public float3 speedAt(float3 place) { return speed + cross(spin, place - 0.5 * (from + to)); }
};
